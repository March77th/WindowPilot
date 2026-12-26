using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern SafeWaitHandle OpenEvent(uint access, bool inherit, string name);

    public static async Task StartReplacementAsync(bool admin, bool restoreStartup = false)
    {
        string id = Guid.NewGuid().ToString("N");
        string args = $"--restart {Sid} {admin} {id}" + (restoreStartup ? " --restore-startup" : "");
        if (admin)
        {
            EnsureProtected();
            using var process = Process.Start(new ProcessStartInfo(Exe) { UseShellExecute = true, Verb = "runas", Arguments = args });
            await WaitForReplacementAsync(id, process);
        }
        else
        {
            StartAsDesktopUser(args);
            await WaitForReplacementAsync(id, null);
        }
    }

    public static void StartAsDesktopUser(string args)
    {
        // 由当前桌面的资源管理器启动，避免子进程继承管理员权限。
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!)!;
        int hwnd = 0;
        dynamic desktop = shell.Windows().FindWindowSW(0, null, 8, out hwnd, 1);
        desktop.Document.Application.ShellExecute(Exe, args, AppContext.BaseDirectory, "open", 1);
    }

    private static async Task WaitForReplacementAsync(string id, Process? process)
    {
        // 只请求 SYNCHRONIZE，跨权限确认同账户的新进程已就绪。
        for (int i = 0; i < 100; i++)
        {
            await Task.Delay(100);
            using var signal = OpenEvent(0x00100000, false, $@"Local\WindowPilot-{id}");
            if (!signal.IsInvalid) return;
            if (process?.HasExited == true)
            {
                throw new InvalidOperationException(process.ExitCode == 2
                    ? "无法恢复管理员自启任务，请检查任务归属和账户权限。"
                    : "管理员实例未能启动，请确认使用当前账户授权。");
            }
        }
        throw new InvalidOperationException("未能以所选权限重新启动，当前实例继续运行。");
    }

    public static async Task<EventWaitHandle?> AnnounceRestartAsync(string[] args)
    {
        EventWaitHandle? ready = null;
        bool restoreStartup = args is [_, "--restart", _, _, _, "--restore-startup"] && Elevated;
        if ((args.Length == 5 || restoreStartup) && args[1] == "--restart" && args[2] == Sid && args[3] == Elevated.ToString()
            && Guid.TryParseExact(args[4], "N", out _))
        {
            // 由接替进程注册自启，避免重置时重复请求管理员授权。
            if (restoreStartup) await ChangeAsync(true, true);
            ready = new EventWaitHandle(true, EventResetMode.ManualReset, $@"Local\WindowPilot-{args[4]}");
        }
        return ready;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(nint token, int infoClass, out int value, int length, out int returned);

    public static bool Elevated { get; } = IsElevated();

    private static bool IsElevated()
    {
        using var user = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static bool CanElevate()
    {
        using var user = WindowsIdentity.GetCurrent();
        // TokenElevationTypeLimited 表示管理员当前使用受限令牌。
        return Elevated || (GetTokenInformation(user.Token, 18, out int type, sizeof(int), out _) && type == 3);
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
            throw new InvalidOperationException("程序或依赖可被普通用户替换，请安装在受保护的目录后再启用管理员运行。");
        }
    }

    private static void CheckTree(DirectoryInfo directory)
    {
        CheckAccess(directory, false);
        foreach (var item in directory.EnumerateFileSystemInfos())
        {
            if (item is DirectoryInfo child) CheckTree(child);
            else CheckAccess(item, false);
        }
    }

    private static void EnsureProtected() => EnsureProtected(AppContext.BaseDirectory);

    public static void EnsureProtected(string directory)
    {
        if (!CanElevate())
        {
            throw new InvalidOperationException("当前账户没有管理员权限。");
        }
        var folder = new DirectoryInfo(directory);
        for (var parent = folder.Parent; parent != null; parent = parent.Parent)
        {
            CheckAccess(parent, true);
        }
        CheckTree(folder);
    }

    private static dynamic Connect()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
        service.Connect();
        return service;
    }

    // 只允许维护当前用户、当前程序的登录任务。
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
            if (definition.Actions.Count != 1 || definition.Actions[1].Type != 0 ||
                !string.Equals((string)definition.Actions[1].Path, Exe, StringComparison.OrdinalIgnoreCase)
                || definition.RegistrationInfo.Author != $"WindowPilot/{Sid}")
            {
                throw new InvalidOperationException("同名任务指向其他安装位置或不属于当前用户，未更改该任务。");
            }
        }
        return task;
    }

    public static (bool Enabled, bool Admin) Read(bool includeDisabled = false)
    {
        dynamic? task = Find(Connect().GetFolder(@"\"));
        return task is not null && (includeDisabled || (bool)task.Enabled) ? (true, (int)task.Definition.Principal.RunLevel == 1) : (false, false);
    }

    private static void Write(bool enable, bool admin)
    {
        if (enable && admin) EnsureProtected();
        dynamic service = Connect();
        dynamic root = service.GetFolder(@"\");
        dynamic? current = Find(root);
        if (enable)
        {
            dynamic task = service.NewTask(0);
            task.RegistrationInfo.Author = $"WindowPilot/{Sid}";
            task.Principal.UserId = Sid;
            task.Principal.LogonType = 3; // TASK_LOGON_INTERACTIVE_TOKEN
            task.Principal.RunLevel = admin ? 1 : 0;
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

    private static Process Elevate(string operation) => Process.Start(new ProcessStartInfo(Exe)
    {
        UseShellExecute = true, Verb = "runas", Arguments = $"{operation} {Sid}",
        WorkingDirectory = AppContext.BaseDirectory
    })!;

    public static bool HandleCommand(string[] args)
    {
        bool handled = args.Length == 3 && args[1] is "--task-admin" or "--task-normal" or "--task-off" or "--admin";
        if (handled && args[2] == Sid && Elevated)
        {
            if (args[1] == "--admin")
            {
                handled = false;
            }
            else
            {
                try
                {
                    Write(args[1] != "--task-off", args[1] == "--task-admin");
                }
                catch (Exception ex) when (IsTaskError(ex))
                {
                    Environment.ExitCode = 1;
                }
            }
        }
        else if (handled)
        {
            Environment.ExitCode = 1;
        }
        return handled;
    }

    public static bool IsTaskError(Exception ex) => ex is COMException or UnauthorizedAccessException or
        IOException or Win32Exception or InvalidOperationException or System.Security.SecurityException;

    public static void StartElevated()
    {
        EnsureProtected();
        using var process = Elevate("--admin");
    }

    public static async Task ChangeAsync(bool enabled, bool admin)
    {
        var previous = await Task.Run(() => Read(includeDisabled: !enabled));
        if (admin) await Task.Run(EnsureProtected);
        if (enabled != previous.Enabled || (enabled && admin != previous.Admin))
        {
            if (!Elevated && (previous.Admin || (enabled && admin)))
            {
                await Task.Run(EnsureProtected);
                using var helper = Elevate(!enabled ? "--task-off" : admin ? "--task-admin" : "--task-normal");
                await helper.WaitForExitAsync();
                if (helper.ExitCode != 0)
                {
                    throw new InvalidOperationException("未能更新登录任务，请检查账户权限。");
                }
            }
            else
            {
                await Task.Run(() => Write(enabled, admin));
            }
            var actual = await Task.Run(() => Read(includeDisabled: !enabled));
            if (actual.Enabled != enabled || (enabled && actual.Admin != admin))
            {
                throw new InvalidOperationException("登录任务实际状态与请求不一致。");
            }
        }
    }
}
