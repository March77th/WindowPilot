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
Filename: "{app}\WindowPilot.exe"; WorkingDir: "{app}"; Description: "立即启动 WindowPilot"; Parameters: "{code:LaunchArgs}"; Flags: postinstall nowait skipifsilent runascurrentuser; Check: AllowLaunch; BeforeInstall: BeforeLaunch

[Code]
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

// 在加载目标目录的任何程序之前检查权限，与 LoginTask.CheckAccess 保持一致。
type
  TAceHeader = record
    Kind, Flags: Byte;
    Size: Word;
    Mask: Cardinal;
  end;

function GetNamedSecurityInfo(Path: String; ObjectType, Info: Cardinal;
  var Owner: NativeUInt; Group: NativeUInt; var Dacl: NativeUInt; Sacl: NativeUInt;
  var Descriptor: NativeUInt): Cardinal;
  external 'GetNamedSecurityInfoW@advapi32.dll stdcall';
function GetAce(Acl: NativeUInt; Index: Cardinal; var Ace: NativeUInt): BOOL;
  external 'GetAce@advapi32.dll stdcall';
function IsWellKnownSid(Sid: NativeUInt; Kind: Integer): BOOL;
  external 'IsWellKnownSid@advapi32.dll stdcall';
function EqualSid(Left, Right: NativeUInt): BOOL;
  external 'EqualSid@advapi32.dll stdcall';
function ConvertStringSidToSid(Text: String; var Sid: NativeUInt): BOOL;
  external 'ConvertStringSidToSidW@advapi32.dll stdcall';
function LocalFree(Address: NativeUInt): NativeUInt;
  external 'LocalFree@kernel32.dll stdcall';
function FileAttributes(Path: String): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';
procedure ReadAce(var Header: TAceHeader; Address, Size: NativeUInt);
  external 'RtlMoveMemory@kernel32.dll stdcall';
procedure ReadCount(var Count: Word; Address, Size: NativeUInt);
  external 'RtlMoveMemory@kernel32.dll stdcall';

var
  CanLaunch, RegisterOnly: Boolean;

function Trusted(Sid, Installer: NativeUInt): Boolean;
begin
  // SYSTEM、Administrators 和 TrustedInstaller。
  Result := IsWellKnownSid(Sid, 22) or IsWellKnownSid(Sid, 26) or EqualSid(Sid, Installer);
end;

procedure CheckAccess(Path: String; Installer: NativeUInt; Ancestor: Boolean);
var
  Owner, Dacl, Descriptor, Ace: NativeUInt;
  Count: Word;
  Header: TAceHeader;
  I: Integer;
  Forbidden: Cardinal;
begin
  // GENERIC_ALL、修改所有者和 DACL、删除对象或子项。非父目录另禁写入。
  Forbidden := $100D0040;
  if not Ancestor then Forbidden := Forbidden or $40000116;
  if ((FileAttributes(Path) and $400) <> 0) or
     (GetNamedSecurityInfo(Path, 1, 5, Owner, 0, Dacl, 0, Descriptor) <> 0) then
    RaiseException('无法验证路径权限：' + Path);
  try
    if (Dacl = 0) or (Owner = 0) or not Trusted(Owner, Installer) then
      RaiseException('目录或文件未受保护：' + Path);
    // ACL.AceCount 在偏移 4 处，标准允许项的 SID 紧随 8 字节头部。
    ReadCount(Count, Dacl + 4, 2);
    for I := 0 to Integer(Count) - 1 do begin
      if not GetAce(Dacl, I, Ace) then RaiseException('无法读取权限：' + Path);
      ReadAce(Header, Ace, 8);
      // 跳过拒绝项和仅继承项，只信任明确授予系统管理账户的写权限。
      if (Header.Kind <> 1) and ((Header.Flags and 8) = 0) and
         ((Header.Mask and Forbidden) <> 0) and
         ((Header.Kind <> 0) or not Trusted(Ace + 8, Installer)) then
        RaiseException('普通用户可能替换程序或依赖：' + Path);
    end;
  finally
    LocalFree(Descriptor);
  end;
end;

procedure CheckInstallDir;
var
  Installer: NativeUInt;
  Dir, Parent, Name, Ext: String;
  FileInfo: TFindRec;
begin
  if not ConvertStringSidToSid('S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464', Installer) then
    RaiseException('无法识别 TrustedInstaller。');
  try
    Dir := ExpandConstant('{app}');
    Parent := Dir;
    while Parent <> ExtractFileDir(Parent) do begin
      Parent := ExtractFileDir(Parent);
      CheckAccess(Parent, Installer, True);
    end;
    CheckAccess(Dir, Installer, False);
    if not FindFirst(Dir + '\*', FileInfo) then RaiseException('无法读取程序目录。');
    try
      repeat
        Name := Lowercase(FileInfo.Name);
        Ext := ExtractFileExt(Name);
        if (Name = 'windowpilot.exe') or (Ext = '.dll') or (Ext = '.pri') or
           (Ext = '.manifest') or (Ext = '.config') or (Name = 'windowpilot.deps.json') or
           (Name = 'windowpilot.runtimeconfig.json') or (Name = 'windowpilot.runtimeconfig.dev.json') then
          CheckAccess(Dir + '\' + FileInfo.Name, Installer, False);
      until not FindNext(FileInfo);
    finally
      FindClose(FileInfo);
    end;
    CheckAccess(Dir + '\Assets', Installer, False);
    CheckAccess(Dir + '\Assets\AppIcon.ico', Installer, False);
  finally
    LocalFree(Installer);
  end;
end;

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
  Locator, Wmi: Variant;
  Code: Integer;
begin
  if (CurStep = ssPostInstall) and not WizardSilent then begin
    try
      Locator := CreateOleObject('WbemScripting.SWbemLocator');
      Wmi := Locator.ConnectServer('.', 'root\cimv2');
      if DesktopSid(Wmi) <> ProcessSid(Wmi, GetCurrentProcessId) then
        RaiseException('请使用当前登录账户的管理员权限启动 WindowPilot。');
      CheckInstallDir;
      RegisterOnly := WizardIsTaskSelected('startup');
      CanLaunch := True;
    except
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
