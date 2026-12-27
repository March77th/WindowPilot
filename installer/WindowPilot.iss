#define SourceRoot "..\artifacts\P10-clean"
#define ProductVersion GetStringFileInfo(SourceRoot + "\WindowPilot.exe", "ProductVersion")
[Setup]
AppId=WindowPilot
AppName=WindowPilot
UninstallDisplayName=WindowPilot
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
Name: "startup"; Description: "开机自启"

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
Filename: "{app}\WindowPilot.exe"; WorkingDir: "{app}"; Description: "立即启动 WindowPilot"; Parameters: "{code:LaunchArgs}"; Flags: postinstall nowait runascurrentuser; Check: AllowLaunch; BeforeInstall: BeforeLaunch

[Code]
const
  ResidentBusy = 'WindowPilot 仍在运行，请退出后重试。';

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

function DesktopSid(var SameUser: Boolean): String;
var
  Locator, Wmi: Variant;
  ShellPID: Cardinal;
begin
  if GetWindowThreadProcessId(GetShellWindow, ShellPID) = 0 then
    RaiseException('未识别当前交互用户。');
  Locator := CreateOleObject('WbemScripting.SWbemLocator');
  Wmi := Locator.ConnectServer('.', 'root\cimv2');
  Result := ProcessSid(Wmi, ShellPID);
  SameUser := Result = ProcessSid(Wmi, GetCurrentProcessId);
end;

var
  CanLaunch, RegisterOnly: Boolean;

function AllowLaunch: Boolean;
begin
  Result := CanLaunch;
end;

function LaunchArgs(Param: String): String;
begin
  if WizardIsTaskSelected('startup') then Result := '--startup' else Result := '';
end;

procedure BeforeLaunch;
begin
  RegisterOnly := False;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
begin
  if CurStep = ssPostInstall then begin
    try
      DesktopSid(CanLaunch);
      if not CanLaunch then
        RaiseException('请使用当前登录账户的管理员权限启动 WindowPilot。');
      RegisterOnly := WizardIsTaskSelected('startup');
    except
      Log(GetExceptionMessage);
      if not WizardSilent then
        MsgBox('安装已完成，已跳过启动和自启设置。' + GetExceptionMessage, mbError, MB_OK);
    end;
  end else if (CurStep = ssDone) and RegisterOnly then begin
    // 原生 [Run] 未执行且选择了自启，只注册任务。
    if not Exec(ExpandConstant('{app}\WindowPilot.exe'), '--install-startup',
      ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
      MsgBox('开机自启设置失败。请在 WindowPilot 常规设置中重新开启。', mbError, MB_OK);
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

function CloseResident(const Sid: String): Boolean;
var
  Name: String;
  Window: HWND;
  I: Integer;
begin
  Result := True;
  Name := 'WindowPilot.' + Sid;
  if CheckForMutexes('Local\' + Name) then begin
    Window := FindWindowByWindowName(Name);
    if Window <> 0 then
      PostMessage(Window, RegisterWindowMessage('WindowPilot.QuitForUninstall'), 0, 0);
    for I := 1 to 50 do begin
      Sleep(100);
      if not CheckForMutexes('Local\' + Name) then Exit;
    end;
    Result := False;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Sid: String;
  SameUser: Boolean;
begin
  Result := '';
  try
    Sid := DesktopSid(SameUser);
  except
    // 无法识别桌面用户时，保留安装器原生的文件占用检查。
    Log(GetExceptionMessage);
    Exit;
  end;
  if not CloseResident(Sid) then
    Result := ResidentBusy;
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
  Sid: String;
  SameUser: Boolean;
begin
  if CurUninstallStep = usUninstall then begin
    try
      Sid := DesktopSid(SameUser);
    except
      NotifyCleanup('无法确认用户身份，已保留用户数据。' + GetExceptionMessage);
      Exit;
    end;
    if not CloseResident(Sid) then begin
      NotifyCleanup(ResidentBusy);
      Abort;
    end;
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
