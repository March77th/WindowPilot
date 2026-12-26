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
var
  Startup: TNewCheckBox;

procedure CurPageChanged(CurPageID: Integer);
begin
  if (CurPageID = wpFinished) and WizardForm.RunList.Visible then begin
    WizardForm.RunList.Height := ScaleY(26);
    Startup := TNewCheckBox.Create(WizardForm);
    Startup.Parent := WizardForm.RunList.Parent;
    Startup.SetBounds(WizardForm.RunList.Left, WizardForm.RunList.Top + WizardForm.RunList.Height,
      WizardForm.RunList.Width, ScaleY(22));
    Startup.Caption := '开机自启';
    Startup.Checked := True;
  end;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Code: Integer;
begin
  Result := True;
  // 先按原用户设置登录任务，再由 [Run] 独立处理立即启动。
  if (CurPageID = wpFinished) and not WizardSilent and (Startup <> nil) and Startup.Checked then begin
    if not ExecAsOriginalUser(ExpandConstant('{app}\WindowPilot.exe'), '--install-startup',
      ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
      MsgBox('开机自启设置失败。请在 WindowPilot 常规设置中重新开启。', mbError, MB_OK);
  end;
end;

function GetShellWindow: HWND;
  external 'GetShellWindow@user32.dll stdcall';
function GetWindowThreadProcessId(Window: HWND; var ProcessID: Cardinal): Cardinal;
  external 'GetWindowThreadProcessId@user32.dll stdcall';
function GetCurrentProcessId: Cardinal;
  external 'GetCurrentProcessId@kernel32.dll stdcall';
function GetFileAttributes(Path: String): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';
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

function ChooseRemoveSettings: Boolean;
var
  Form: TSetupForm;
  Option: TNewCheckBox;
  Confirm: TNewButton;
begin
  Form := CreateCustomForm(340, 96, False, True);
  try
    Form.Caption := '卸载 WindowPilot';
    Option := TNewCheckBox.Create(Form);
    Option.Parent := Form;
    Option.SetBounds(ScaleX(16), ScaleY(14), Form.ClientWidth - ScaleX(32), ScaleY(24));
    Option.Caption := '同时删除当前用户的 WindowPilot 配置';
    Option.Checked := False;
    Confirm := TNewButton.Create(Form);
    Confirm.Parent := Form;
    Confirm.SetBounds(Form.ClientWidth - ScaleX(106), ScaleY(55), ScaleX(90), ScaleY(26));
    Confirm.Caption := '继续卸载';
    Confirm.Default := True;
    Confirm.ModalResult := mrOk;
    Result := (Form.ShowModal() = mrOk) and Option.Checked;
  finally
    Form.Free;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ShellPID: Cardinal;
  Locator, Wmi: Variant;
  Sid, Dir: String;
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
      // 提权时可能输入了另一个账户的凭据，不能清除此账户的配置。
      if Sid = ProcessSid(Wmi, GetCurrentProcessId) then begin
        if not CredDelete('WindowPilot/WebDAV', 1, 0) then
          if DLLGetLastError <> 1168 then
            NotifyCleanup('未能移除 WebDAV 凭据。');
        Dir := ExpandConstant('{localappdata}\WindowPilot');
        // 不跟随用户目录下的联接或符号链接。
        if DirExists(Dir) and ((GetFileAttributes(Dir) and $400) <> 0) then
          NotifyCleanup('配置目录是重解析点，已保留。')
        else if FileExists(Dir + '\settings.json') and not UninstallSilent then
          if ChooseRemoveSettings then begin
            if not DeleteFile(Dir + '\settings.json') then
              NotifyCleanup('未能删除配置文件。');
            DeleteFile(Dir + '\settings.json.tmp');
            RemoveDir(Dir);
          end;
      end else
        NotifyCleanup('卸载授权账户与登录用户不同。已保留本机配置，请登录原账户后在凭据管理器中移除 WindowPilot/WebDAV。');
    except
      NotifyCleanup('无法确认用户身份，已保留用户数据。' + GetExceptionMessage);
    end;
  end;
end;
