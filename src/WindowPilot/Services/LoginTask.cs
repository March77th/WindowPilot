using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.TaskScheduler;
using Windows.Win32;
using Windows.Win32.System.RemoteDesktop;
using Task = System.Threading.Tasks.Task;

namespace WindowPilot.Services;

internal static class LoginTask
{
    private static readonly string Sid = WindowsIdentity.GetCurrent().User!.Value;
#if DEBUG
    private const string Name = "WindowPilot.Debug";
#else
    private const string Name = "WindowPilot";
#endif
    private const string Administrators = "S-1-5-32-544";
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

    // 跨账户授权时不能把管理员的配置和任务当成桌面用户的。
    public static bool IsSessionUser()
    {
        static unsafe string ReadField(WTS_INFO_CLASS field)
        {
            if (!PInvoke.WTSQuerySessionInformation(default, uint.MaxValue, field, out var buffer, out _))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            try { return buffer.ToString(); }
            finally { PInvoke.WTSFreeMemory(buffer); }
        }

        var account = new NTAccount(ReadField(WTS_INFO_CLASS.WTSDomainName), ReadField(WTS_INFO_CLASS.WTSUserName));
        return account.Translate(typeof(SecurityIdentifier)).Value == Sid;
    }

    // 区分未创建和已失效的任务，避免更新或删除其他程序的同名任务。
    private static bool? ReadState(TaskFolder root)
    {
        using var tasks = root.Tasks;
        Microsoft.Win32.TaskScheduler.Task task;
        try
        {
            task = tasks[Name];
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        using (task)
        {
            return MatchesDefinition(task.Definition) && task.Enabled;
        }
    }

    private static bool MatchesDefinition(TaskDefinition definition)
    {
        // 迁移安装位置时旧文件可能已不存在，先按作者和单一无参动作确认归属。
        if (definition.RegistrationInfo.Author != Name ||
            definition.Actions is not [ExecAction action] || !string.IsNullOrEmpty(action.Arguments) ||
            !string.Equals(Path.GetFileName(action.Path), Path.GetFileName(Exe), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("同名任务不属于 WindowPilot，未更改该任务。");
        }

        string? group = definition.Principal.GroupId;
        return definition.Principal.RunLevel == TaskRunLevel.Highest &&
            !string.IsNullOrEmpty(group) && (group == Administrators ||
                new NTAccount(group).Translate(typeof(SecurityIdentifier)).Value == Administrators) &&
            definition.Triggers is [LogonTrigger { Enabled: true } trigger] && string.IsNullOrEmpty(trigger.UserId) &&
            string.Equals(action.Path, Exe, StringComparison.OrdinalIgnoreCase);
    }

    private static TaskDefinition CreateDefinition(TaskService service)
    {
        var task = service.NewTask();
        task.RegistrationInfo.Author = Name;
        task.Principal.GroupId = Administrators;
        task.Principal.RunLevel = TaskRunLevel.Highest;
        task.Triggers.Add(new LogonTrigger());
        task.Actions.Add(new ExecAction(Exe, null, AppContext.BaseDirectory));
        task.Settings.DisallowStartIfOnBatteries = false;
        task.Settings.StopIfGoingOnBatteries = false;
        task.Settings.ExecutionTimeLimit = TimeSpan.Zero;
        task.Settings.MultipleInstances = TaskInstancesPolicy.Parallel;
        return task;
    }

    public static bool Read()
    {
        using var service = new TaskService();
        using var root = service.RootFolder;
        return ReadState(root) == true;
    }

    public static void Change(bool enable)
    {
        using var service = new TaskService();
        using var root = service.RootFolder;
        bool? current = ReadState(root);
        if (enable && current != true)
        {
            using var task = CreateDefinition(service);
            var mode = current == null ? TaskCreation.Create : TaskCreation.Update;
            using var registered = root.RegisterTaskDefinition(Name, task, mode, Administrators, logonType: TaskLogonType.Group);
        }
        else if (!enable && current != null)
        {
            root.DeleteTask(Name);
        }

        bool? actual = ReadState(root);
        if (enable ? actual != true : actual != null)
            throw new InvalidOperationException("登录任务实际状态与请求不一致。");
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
}
