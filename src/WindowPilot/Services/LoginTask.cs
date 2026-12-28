using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;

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
    private const int GroupLogon = 4; // TASK_LOGON_GROUP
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
            if (definition.RegistrationInfo.Author != Name ||
                definition.Actions.Count != 1 || definition.Actions[1].Type != 0 ||
                !string.Equals(Path.GetFileName((string)definition.Actions[1].Path), Path.GetFileName(Exe), StringComparison.OrdinalIgnoreCase) ||
                !string.IsNullOrEmpty((string)definition.Actions[1].Arguments))
            {
                throw new InvalidOperationException("同名任务不属于 WindowPilot，未更改该任务。");
            }
        }
        return task;
    }

    private static bool IsEnabled(dynamic task)
    {
        dynamic definition = task.Definition;
        string? group = definition.Principal.GroupId;
        // 任务计划程序可能将内置组 SID 读回为本地化组名。
        return task.Enabled && definition.Principal.RunLevel == 1 &&
            !string.IsNullOrEmpty(group) && (group == Administrators ||
                new NTAccount(group).Translate(typeof(SecurityIdentifier)).Value == Administrators) &&
            definition.Triggers.Count == 1 && definition.Triggers[1].Type == 9 &&
            definition.Triggers[1].Enabled && string.IsNullOrEmpty((string)definition.Triggers[1].UserId) &&
            string.Equals((string)definition.Actions[1].Path, Exe, StringComparison.OrdinalIgnoreCase);
    }

    public static bool Read()
    {
        dynamic? task = Find(Connect().GetFolder(@"\"));
        return task != null && IsEnabled(task);
    }

    public static void Change(bool enable)
    {
        dynamic service = Connect();
        dynamic root = service.GetFolder(@"\");
        dynamic? current = Find(root);
        if (enable && (current == null || !IsEnabled(current)))
        {
            dynamic task = service.NewTask(0);
            task.RegistrationInfo.Author = Name;
            task.Principal.GroupId = Administrators;
            task.Principal.LogonType = GroupLogon;
            task.Principal.RunLevel = 1; // TASK_RUNLEVEL_HIGHEST
            task.Triggers.Create(9); // 不限定用户，由管理员组决定登录时是否启动。
            dynamic action = task.Actions.Create(0);
            action.Path = Exe;
            action.WorkingDirectory = AppContext.BaseDirectory;
            task.Settings.DisallowStartIfOnBatteries = false;
            task.Settings.StopIfGoingOnBatteries = false;
            task.Settings.ExecutionTimeLimit = "PT0S";
            task.Settings.MultipleInstances = 0; // 会话内的单实例由应用仲裁。
            root.RegisterTaskDefinition(Name, task, current == null ? 2 : 4, Administrators, null, GroupLogon);
        }
        else if (!enable && current != null)
        {
            root.DeleteTask(Name, 0);
        }

        dynamic? actual = Find(root);
        if (enable ? actual == null || !IsEnabled(actual) : actual != null)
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
