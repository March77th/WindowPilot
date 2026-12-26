#define SourceRoot "..\artifacts\P10-clean"
#define ProductVersion GetStringFileInfo(SourceRoot + "\WindowPilot.exe", "ProductVersion")
[Setup]
AppId=WindowPilot
AppName=WindowPilot
AppVersion={#ProductVersion}
VersionInfoVersion={#ProductVersion}
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DefaultDirName={autopf}\WindowPilot
DisableDirPage=no
DefaultGroupName=WindowPilot
DisableProgramGroupPage=no
AllowNoIcons=yes
UninstallDisplayIcon={app}\WindowPilot.exe
WizardStyle=modern
OutputDir=..\artifacts\installer
OutputBaseFilename=WindowPilot-{#ProductVersion}-win-x64-Setup
Compression=lzma2
SolidCompression=yes
RestartApplications=no
UsePreviousTasks=no

[Languages]
Name: "zhcn"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"

[Files]
Source: "{#SourceRoot}\*.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceRoot}\WindowPilot.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceRoot}\WindowPilot.pri"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceRoot}\WindowPilot.deps.json"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceRoot}\WindowPilot.runtimeconfig.json"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceRoot}\Assets\AppIcon.ico"; DestDir: "{app}\Assets"; Flags: ignoreversion

[Icons]
Name: "{group}\WindowPilot"; Filename: "{app}\WindowPilot.exe"; WorkingDir: "{app}"
Name: "{commondesktop}\WindowPilot"; Filename: "{app}\WindowPilot.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\WindowPilot.exe"; WorkingDir: "{app}"; Description: "立即启动 WindowPilot"; Flags: postinstall nowait skipifsilent runasoriginaluser

[Code]
procedure CurPageChanged(CurPageID: Integer);
begin
  if (CurPageID = wpFinished) and WizardForm.RunList.Visible then
    WizardForm.RunList.AddCheckBox('开机自启', '', 0, True, True, False, True, nil);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Code: Integer;
  Startup: Boolean;
begin
  Result := True;
  if (CurPageID = wpFinished) and not WizardSilent and WizardForm.RunList.Visible then begin
    // 只把原生的“立即启动”项交给 [Run] 处理。
    Startup := WizardForm.RunList.Checked[1];
    WizardForm.RunList.Items.Delete(1);
    if Startup then begin
      if not ExecAsOriginalUser(ExpandConstant('{app}\WindowPilot.exe'), '--install-startup',
        ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
        MsgBox('开机自启设置失败。请在 WindowPilot 常规设置中重新开启。', mbError, MB_OK);
    end;
  end;
end;

function GetShellWindow: HWND;
  external 'GetShellWindow@user32.dll stdcall';
function GetWindowThreadProcessId(Window: HWND; var ProcessID: Cardinal): Cardinal;
  external 'GetWindowThreadProcessId@user32.dll stdcall';
function GetCurrentProcessId: Cardinal;
  external 'GetCurrentProcessId@kernel32.dll stdcall';
function CredDelete(Target: String; CredentialType, Flags: Cardinal): BOOL;
  external 'CredDeleteW@advapi32.dll stdcall';

function ProcessSid(Wmi: Variant; ProcessID: Cardinal): String;
var
  Proc, Owner: Variant;
begin
  Proc := Wmi.Get('Win32_Process.Handle="' + IntToStr(ProcessID) + '"');
  Owner := Proc.ExecMethod_('GetOwnerSid');
  if Owner.Properties_.Item('ReturnValue').Value <> 0 then
    RaiseException('无法确定登录账户。');
  Result := Owner.Properties_.Item('Sid').Value;
end;

procedure RemoveLoginTask(Sid: String);
var
  Scheduler, Folder, Tasks, Task, Definition: Variant;
  I: Integer;
begin
  Scheduler := CreateOleObject('Schedule.Service');
  Scheduler.Connect();
  Folder := Scheduler.GetFolder('\');
  Tasks := Folder.GetTasks(1);
  for I := 1 to Tasks.Count do begin
    Task := Tasks.Item(I);
    if Task.Name = 'WindowPilot-' + Sid then begin
      Definition := Task.Definition;
      if (Definition.RegistrationInfo.Author = 'WindowPilot/' + Sid) and
         (Definition.Actions.Count = 1) and
         (CompareText(Definition.Actions.Item(1).Path, ExpandConstant('{app}\WindowPilot.exe')) = 0) then
        Folder.DeleteTask(Task.Name, 0);
      Break;
    end;
  end;
end;

procedure NotifyCleanup(const Text: String);
begin
  Log(Text);
  if not UninstallSilent then
    MsgBox(Text, mbInformation, MB_OK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ShellPID: Cardinal;
  Locator, Wmi: Variant;
  Sid: String;
begin
  if CurUninstallStep = usUninstall then begin
    try
      if GetWindowThreadProcessId(GetShellWindow, ShellPID) = 0 then
        RaiseException('未识别当前交互用户。');
      Locator := CreateOleObject('WbemScripting.SWbemLocator');
      Wmi := Locator.ConnectServer('.', 'root\cimv2');
      Sid := ProcessSid(Wmi, ShellPID);
      try
        RemoveLoginTask(Sid);
      except
        NotifyCleanup('无法删除当前用户的登录任务。' + GetExceptionMessage);
      end;
      // 只在卸载进程与登录用户同账户时删除 WebDAV 凭据。
      if Sid = ProcessSid(Wmi, GetCurrentProcessId) then begin
        if not CredDelete('WindowPilot/WebDAV', 1, 0) then
          if DLLGetLastError <> 1168 then
            NotifyCleanup('未能移除 WebDAV 凭据。');
      end else
        NotifyCleanup('卸载授权账户与登录用户不同。请登录原账户后在凭据管理器中移除 WindowPilot/WebDAV。');
    except
      NotifyCleanup('无法确认用户身份，已保留用户数据。' + GetExceptionMessage);
    end;
  end;
end;
