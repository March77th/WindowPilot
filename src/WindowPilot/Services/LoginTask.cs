using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace WindowPilot.Services;

internal static class LoginTask
{
    private static readonly string Sid = WindowsIdentity.GetCurrent().User!.Value;
#if DEBUG
    private static readonly string Name = $"WindowPilot.Debug-{Sid}";
#else
    private static readonly string Name = $"WindowPilot-{Sid}";
#endif
    private static readonly string Exe = Environment.ProcessPath!;

    public static async Task StartReplacementAsync()
    {
        string id = Guid.NewGuid().ToString("N");
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, $@"Local\WindowPilot-{id}");
        using var process = Process.Start(Exe, $"--restart {Sid} {id}");
        if (!await Task.Run(() => ready.WaitOne(TimeSpan.FromSeconds(10))))
            throw new InvalidOperationException("新实例未能启动，当前实例继续运行。");
    }

    public static bool AnnounceRestart(string[] args)
    {
        bool confirmed = false;
        if (args is [_, "--restart", var sid, var id] && sid == Sid && Guid.TryParseExact(id, "N", out _) &&
            EventWaitHandle.TryOpenExisting($@"Local\WindowPilot-{id}", out var ready))
        {
            using (ready) confirmed = ready.Set();
        }
        return confirmed;
    }

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WTSQuerySessionInformation(nint server, int session, int field, out nint value, out int bytes);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(nint value);

    // 跨账户授权时不能把管理员的配置和任务当成桌面用户的。
    public static bool IsSessionUser()
    {
        static string ReadField(int field)
        {
            if (!WTSQuerySessionInformation(0, -1, field, out var buffer, out _))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            try { return Marshal.PtrToStringUni(buffer)!; }
            finally { WTSFreeMemory(buffer); }
        }

        var account = new NTAccount(ReadField(7), ReadField(5)); // WTSDomainName、WTSUserName
        return account.Translate(typeof(SecurityIdentifier)).Value == Sid;
    }

    private static bool Trusted(SecurityIdentifier sid) => sid.Value is
        "S-1-5-18" or "S-1-5-32-544" or "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";

    private static void CheckAccess(FileSystemInfo item, bool ancestor)
    {
        FileSystemSecurity security = item is DirectoryInfo directory ? directory.GetAccessControl() : ((FileInfo)item).GetAccessControl();
        var forbidden = FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.Delete |
            FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership | (FileSystemRights)0x10000000;
        if (!ancestor)
        {
            forbidden |= FileSystemRights.Write | (FileSystemRights)0x40000000;
        }
        bool unsafeAccess = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
            .Any(rule => rule.AccessControlType == AccessControlType.Allow &&
                !rule.PropagationFlags.HasFlag(PropagationFlags.InheritOnly) && (rule.FileSystemRights & forbidden) != 0
                && !Trusted((SecurityIdentifier)rule.IdentityReference));
        if (unsafeAccess || !Trusted((SecurityIdentifier)security.GetOwner(typeof(SecurityIdentifier))!)
            || item.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw new InvalidOperationException("程序或依赖可被普通用户替换，请安装在受保护的目录后再开启自启。");
        }
    }

    private static void EnsureProtected(string directory)
    {
        var folder = new DirectoryInfo(directory);
        for (var parent = folder.Parent; parent != null; parent = parent.Parent)
        {
            CheckAccess(parent, true);
        }
        // 发布依赖平铺在程序目录；无关文档和数据子目录不参与提权判断。
        CheckAccess(folder, false);
        foreach (var file in folder.EnumerateFiles())
        {
            if (file.Extension.ToLowerInvariant() is ".dll" or ".pri" or ".manifest" or ".config" ||
                file.Name.Equals("WindowPilot.exe", StringComparison.OrdinalIgnoreCase) ||
                file.Name.ToLowerInvariant() is "windowpilot.deps.json" or "windowpilot.runtimeconfig.json" or "windowpilot.runtimeconfig.dev.json")
            {
                CheckAccess(file, false);
            }
        }
        var assets = new DirectoryInfo(Path.Combine(directory, "Assets"));
        if (assets.Exists)
        {
            CheckAccess(assets, false);
            var icon = new FileInfo(Path.Combine(assets.FullName, "AppIcon.ico"));
            if (icon.Exists) CheckAccess(icon, false);
        }
    }

    private static dynamic Connect()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
        service.Connect();
        return service;
    }

    // 迁移安装位置时旧文件可能已不存在，按任务归属和动作识别。
    private static dynamic? Find(dynamic root)
    {
        dynamic? task = null;
        try
        {
            task = root.GetTask(Name);
        }
        catch (Exception ex) when (ex.HResult == unchecked((int)0x80070002))
        {
            // 任务尚未创建。
        }
        if (task != null)
        {
            dynamic definition = task.Definition;
            string? user = definition.Principal.UserId;
            // 任务计划程序可能把 SID 读回为本地用户名。
            if (definition.RegistrationInfo.Author != $"WindowPilot/{Sid}" || string.IsNullOrEmpty(user) ||
                (user != Sid && new NTAccount(user).Translate(typeof(SecurityIdentifier)).Value != Sid) ||
                definition.Actions.Count != 1 || definition.Actions[1].Type != 0 ||
                !string.Equals(Path.GetFileName((string)definition.Actions[1].Path), Path.GetFileName(Exe), StringComparison.OrdinalIgnoreCase) ||
                !string.IsNullOrEmpty((string)definition.Actions[1].Arguments))
            {
                throw new InvalidOperationException("同名任务不属于当前用户的 WindowPilot，未更改该任务。");
            }
        }
        return task;
    }

    public static (bool Enabled, bool Admin, bool CurrentPath) Read(bool includeDisabled = false)
    {
        dynamic? task = Find(Connect().GetFolder(@"\"));
        return task is not null && (includeDisabled || (bool)task.Enabled)
            ? (true, (int)task.Definition.Principal.RunLevel == 1,
                string.Equals((string)task.Definition.Actions[1].Path, Exe, StringComparison.OrdinalIgnoreCase))
            : (false, false, false);
    }

    private static void Write(bool enable)
    {
        if (enable) EnsureProtected(AppContext.BaseDirectory);
        dynamic service = Connect();
        dynamic root = service.GetFolder(@"\");
        dynamic? current = Find(root);
        if (enable)
        {
            dynamic task = service.NewTask(0);
            task.RegistrationInfo.Author = $"WindowPilot/{Sid}";
            task.Principal.UserId = Sid;
            task.Principal.LogonType = 3; // TASK_LOGON_INTERACTIVE_TOKEN
            task.Principal.RunLevel = 1; // TASK_RUNLEVEL_HIGHEST
            task.Triggers.Create(9).UserId = Sid; // TASK_TRIGGER_LOGON
            dynamic action = task.Actions.Create(0);
            action.Path = Exe;
            action.WorkingDirectory = AppContext.BaseDirectory;
            task.Settings.DisallowStartIfOnBatteries = false;
            task.Settings.StopIfGoingOnBatteries = false;
            task.Settings.ExecutionTimeLimit = "PT0S";
            task.Settings.MultipleInstances = 0; // 会话内的单实例由应用仲裁。
            root.RegisterTaskDefinition(Name, task, current == null ? 2 : 4, Sid, null, 3);
        }
        else if (current != null)
        {
            root.DeleteTask(Name, 0);
        }
    }

    public static bool IsTaskError(Exception ex) => ex is COMException or UnauthorizedAccessException or
        IOException or Win32Exception or InvalidOperationException or System.Security.SecurityException or IdentityNotMappedException;

    public static string Describe(Exception error) => error switch
    {
        UnauthorizedAccessException or System.Security.SecurityException or Win32Exception { NativeErrorCode: 5 }
            or COMException { HResult: unchecked((int)0x80070005) } => "访问被拒绝，请检查账户和程序目录的权限。",
        IdentityNotMappedException => "无法识别当前登录账户，请重新登录 Windows 后重试。",
        COMException => "无法操作开机自启，请检查 Windows 任务计划程序服务。",
        Win32Exception { NativeErrorCode: 1223 } => "操作已取消。",
        Win32Exception => "Windows 未能完成操作，请检查程序文件及当前账户权限。",
        IOException => "无法访问文件，请检查路径、磁盘空间和写入权限。",
        _ => error.Message
    };

    public static async Task ChangeAsync(bool enabled)
    {
        var previous = await Task.Run(() => Read(includeDisabled: !enabled));
        if (enabled != previous.Enabled || (enabled && (!previous.Admin || !previous.CurrentPath)))
        {
            await Task.Run(() => Write(enabled));
            var actual = await Task.Run(() => Read(includeDisabled: !enabled));
            if (actual.Enabled != enabled || (enabled && (!actual.Admin || !actual.CurrentPath)))
                throw new InvalidOperationException("登录任务实际状态与请求不一致。");
        }
    }
}
