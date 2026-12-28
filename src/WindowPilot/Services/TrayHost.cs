using H.NotifyIcon;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;
using static Windows.Win32.PInvoke;

namespace WindowPilot.Services;

internal sealed class TrayHost : IDisposable
{
    private static readonly uint ShowMessage = RegisterWindowMessage("WindowPilot.ShowSettings");
    private static readonly uint QuitMessage = RegisterWindowMessage("WindowPilot.QuitForUninstall");
    private readonly TaskbarIcon _icon;
    private readonly SUBCLASSPROC _callback;
    private readonly HWND _hwnd;
    public Hotkeys Hotkeys { get; }

    public TrayHost(string name, Action show, Action quit, Preferences preferences)
    {
        var open = new XamlUICommand();
        var exit = new XamlUICommand();
        open.ExecuteRequested += (_, _) => show();

        _icon = new TaskbarIcon
        {
            Icon = new System.Drawing.Icon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico")),
            ToolTipText = "WindowPilot",
            NoLeftClickDelay = true,
            LeftClickCommand = open,
            ContextFlyout = new MenuFlyout
            {
                Items =
                {
                    new MenuFlyoutItem { Text = "打开设置", Command = open },
                    new MenuFlyoutItem { Text = "退出程序", Command = exit }
                }
            }
        };
        void RequestQuit() => _icon.DispatcherQueue.TryEnqueue(() => quit());
        exit.ExecuteRequested += (_, _) => RequestQuit();
        try
        {
            _icon.ForceCreate(enablesEfficiencyMode: false);
        }
        catch (InvalidOperationException) when (_icon.TrayIcon.MessageWindow.IsCreated)
        {
            // 登录时托盘可能尚未就绪，组件收到 TaskbarCreated 后会重建图标。
        }

        // 复用组件的消息窗口接收快捷键、重复启动和安装器退出请求。
        _hwnd = (HWND)_icon.TrayIcon.MessageWindow.Handle;
        Hotkeys = new Hotkeys(_hwnd, preferences);
        _callback = HandleMessage;
        SetWindowSubclass(_hwnd, _callback, 1, 0);
        ChangeWindowMessageFilterEx(_hwnd, RegisterWindowMessage("TaskbarCreated"), WINDOW_MESSAGE_FILTER_ACTION.MSGFLT_ALLOW);
        SetWindowText(_hwnd, name);

        LRESULT HandleMessage(HWND window, uint message, WPARAM wParam, LPARAM lParam, nuint id, nuint data)
        {
            if (message == WM_HOTKEY) Hotkeys.Dispatch((int)wParam.Value);
            else if (message == ShowMessage) _icon.DispatcherQueue.TryEnqueue(() => show());
            else if (message == QuitMessage) RequestQuit();

            return DefSubclassProc(window, message, wParam, lParam);
        }
    }

    public static void ActivateExisting(string name)
    {
        // 同时冷启动时，第一个实例可能还在创建宿主。
        HWND hwnd = default;
        for (int i = 0; i < 60 && hwnd.IsNull; i++)
        {
            hwnd = FindWindow(null, name);
            if (hwnd.IsNull)
            {
                Thread.Sleep(50);
            }
        }

        if (!hwnd.IsNull)
        {
            GetWindowThreadProcessId(hwnd, out var process);
            AllowSetForegroundWindow(process);
            PostMessage(hwnd, ShowMessage, 0, 0);
        }
    }

    public void Notify(string message)
    {
        try
        {
            _icon.ShowNotification("WindowPilot", message);
        }
        catch (InvalidOperationException)
        {
            // 资源管理器重启时通知可能无法投递，不能中断当前操作。
        }
    }

    public void Dispose()
    {
        Hotkeys.Dispose();
        RemoveWindowSubclass(_hwnd, _callback, 1);
        _icon.Dispose();
    }
}
