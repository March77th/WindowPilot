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
DisableProgramGroupPage=yes
UsePreviousGroup=no
AllowNoIcons=no
SetupIconFile={#SourceRoot}\Assets\AppIcon.ico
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

function GetShellWindow: HWND;
  external 'GetShellWindow@user32.dll stdcall';
function GetWindowThreadProcessId(Window: HWND; var ProcessID: Cardinal): Cardinal;
  external 'GetWindowThreadProcessId@user32.dll stdcall';
function GetCurrentProcessId: Cardinal;
  external 'GetCurrentProcessId@kernel32.dll stdcall';
function RegisterWindowMessage(Name: String): Cardinal;
  external 'RegisterWindowMessageW@user32.dll stdcall';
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

function DesktopSid(Wmi: Variant): String;
var
  ShellPID: Cardinal;
begin
  if GetWindowThreadProcessId(GetShellWindow, ShellPID) = 0 then
    RaiseException('未识别当前交互用户。');
  Result := ProcessSid(Wmi, ShellPID);
end;

procedure FinishInstall(Startup, Launch: Boolean);
var
  Locator, Wmi: Variant;
  Sid, Dir, Exe, CheckDir: String;
  Mode, Code: Integer;
  Params: String;
begin
  Locator := CreateOleObject('WbemScripting.SWbemLocator');
  Wmi := Locator.ConnectServer('.', 'root\cimv2');
  Sid := DesktopSid(Wmi);
  if Sid <> ProcessSid(Wmi, GetCurrentProcessId) then
    RaiseException('请使用当前登录账户的管理员权限启动 WindowPilot。');
  Dir := ExpandConstant('{app}');
  Exe := Dir + '\WindowPilot.exe';

  // 仅由安装包中的可信副本检查目标目录，不能先提升未经验证的目标程序。
  ExtractTemporaryFiles('{app}\*');
  CheckDir := ExpandConstant('{tmp}\') + '{app}';
  if not Exec(CheckDir + '\WindowPilot.exe', '--install-check ' + Sid + ' "' + Dir + '"',
    CheckDir, SW_HIDE, ewWaitUntilTerminated, Mode) or (Mode <> 10) then
    RaiseException('无法验证安装目录或登录账户，请检查目录权限。');

  if Launch then begin
    Params := '--install-launch ' + Sid;
    if Startup then Params := Params + ' --startup';
    if not Exec(Exe, Params, Dir, SW_SHOWNORMAL, ewNoWait, Code) then
      MsgBox('无法启动 WindowPilot，请从开始菜单打开。', mbError, MB_OK);
  end else if Startup then begin
    if not Exec(Exe, '--install-startup ' + Sid, Dir, SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
      MsgBox('开机自启设置失败。请在 WindowPilot 常规设置中重新开启。', mbError, MB_OK);
  end;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Startup, Launch: Boolean;
begin
  Result := True;
  if (CurPageID = wpFinished) and not WizardSilent and WizardForm.RunList.Visible then begin
    Launch := WizardForm.RunList.Checked[0];
    Startup := WizardForm.RunList.Checked[1];
    WizardForm.RunList.Items.Delete(1);
    // 两项均在核对账户后执行，避免 [Run] 再次启动。
    WizardForm.RunList.Checked[0] := False;
    if Startup or Launch then begin
      try
        FinishInstall(Startup, Launch);
      except
        MsgBox('安装已完成，未能执行完成页选项。' + GetExceptionMessage, mbError, MB_OK);
      end;
    end;
  end;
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

procedure CloseResident(const Sid: String);
var
  Name: String;
  Window: HWND;
  I: Integer;
begin
  // 先让设置窗口完成最后一次保存，再删除配置。
  Name := 'WindowPilot.' + Sid;
  if CheckForMutexes('Local\' + Name) then begin
    Window := FindWindowByWindowName(Name);
    if Window <> 0 then
      PostMessage(Window, RegisterWindowMessage('WindowPilot.QuitForUninstall'), 0, 0);
    for I := 1 to 50 do begin
      if not CheckForMutexes('Local\' + Name) then Exit;
      Sleep(100);
    end;
    NotifyCleanup('WindowPilot 仍在运行，请完成当前操作并退出程序后再卸载。');
    Abort;
  end;
end;

procedure RemoveSettings;
var
  Dir, Config: String;
begin
  Dir := ExpandConstant('{localappdata}\WindowPilot');
  Config := Dir + '\settings.json';
  // 只删除程序写入的文件，保留用户自行导出的备份。
  DeleteFile(Config + '.tmp');
  DeleteFile(Config);
  if FileExists(Config) or FileExists(Config + '.tmp') then
    NotifyCleanup('未能完全清除本地设置，请检查 ' + Dir)
  else
    RemoveDir(Dir);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Locator, Wmi: Variant;
  Sid: String;
  SameUser: Boolean;
begin
  if CurUninstallStep = usUninstall then begin
    try
      Locator := CreateOleObject('WbemScripting.SWbemLocator');
      Wmi := Locator.ConnectServer('.', 'root\cimv2');
      Sid := DesktopSid(Wmi);
      SameUser := Sid = ProcessSid(Wmi, GetCurrentProcessId);
    except
      NotifyCleanup('无法确认用户身份，已保留用户数据。' + GetExceptionMessage);
      Exit;
    end;
    CloseResident(Sid);
    try
      RemoveLoginTask(Sid);
    except
      NotifyCleanup('无法删除当前用户的登录任务。' + GetExceptionMessage);
    end;
    if SameUser then begin
      RemoveSettings;
      if not CredDelete('WindowPilot/WebDAV', 1, 0) then
        if DLLGetLastError <> 1168 then
          NotifyCleanup('未能移除 WebDAV 凭据。');
    end else
      NotifyCleanup('卸载授权账户与登录用户不同。请在原账户下清除本地设置和 WindowPilot/WebDAV 凭据。');
  end;
end;
