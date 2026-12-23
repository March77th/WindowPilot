using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using static WindowPilot.Interop.Shell;

namespace WindowPilot.Services;

internal sealed class TrayHost : IDisposable
{
    private static readonly uint ShowMessage = RegisterWindowMessage("WindowPilot.ShowSettings");
    private readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    // 不激活宿主，保留 WinUI 消息循环及接收广播所需的顶层 HWND。
    private readonly Window _host = new();
    private readonly SubclassProc _callback;
    private readonly Action _show;
    private readonly Action _quit;
    private IconData _icon;
    public bool Paused { get; private set; }
    public Hotkeys Hotkeys { get; }
    private readonly DispatcherTimer _retry = new() { Interval = TimeSpan.FromSeconds(2) };

    public TrayHost(string name, Action show, Action quit, Preferences preferences)
    {
        _show = show;
        _quit = quit;
        _host.AppWindow.IsShownInSwitchers = false;
        _callback = HandleMessage;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_host);
        Hotkeys = new Hotkeys(hwnd, preferences);
        SetWindowSubclass(hwnd, _callback, 1, 0);
        // 普通权限的副本只可请求显示设置，不传递参数。
        ChangeWindowMessageFilterEx(hwnd, ShowMessage, 1, 0);
        ChangeWindowMessageFilterEx(hwnd, _taskbarCreated, 1, 0);
        _icon = new IconData
        {
            Size = Marshal.SizeOf<IconData>(),
            Window = hwnd, Id = 1,
            Flags = 1 | 2 | 4, // 消息、图标、提示
            Callback = TrayMessage,
            Icon = ExtractIcon(0, Environment.ProcessPath!, 0),
            Tip = "WindowPilot · 运行中"
        };
        _retry.Tick += (_, _) => RegisterIcon();
        RegisterIcon();
        _host.Title = name;
    }

    public static void ActivateExisting(string name)
    {
        // 同时冷启动时，第一个实例可能还在创建宿主。
        nint hwnd = 0;
        for (int i = 0; i < 60 && hwnd == 0; i++)
        {
            hwnd = FindWindow(null, name);
            if (hwnd == 0)
            {
                Thread.Sleep(50);
            }
        }

        if (hwnd != 0)
        {
            GetWindowThreadProcessId(hwnd, out var process);
            AllowSetForegroundWindow(process);
            PostMessage(hwnd, ShowMessage, 0, 0);
        }
    }

    private nint HandleMessage(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == 0x0312) // WM_HOTKEY
        {
            Hotkeys.Dispatch((int)wParam);
        }
        else if (message == _taskbarCreated)
        {
            RegisterIcon();
        }
        else if (message == ShowMessage || (message == TrayMessage && lParam == LeftUp))
        {
            _host.DispatcherQueue.TryEnqueue(() => _show());
        }
        else if (message == TrayMessage && lParam == RightUp)
        {
            OpenMenu();
        }

        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    private void RegisterIcon()
    {
        // 登录或资源管理器重启时，通知区域可能尚未就绪。
        if (Shell_NotifyIcon(Add, ref _icon) || Shell_NotifyIcon(Modify, ref _icon))
        {
            _retry.Stop();
        }
        else
        {
            _retry.Start();
        }
    }

    public void TogglePause()
    {
        Paused = !Paused;
        _icon.Tip = Paused ? "WindowPilot · 自动居中已暂停" : "WindowPilot · 运行中";
        Shell_NotifyIcon(Modify, ref _icon);
    }

    public void Notify(string message)
    {
        _icon.Flags |= 16; // NIF_INFO
        _icon.InfoTitle = "WindowPilot";
        _icon.Info = message;
        Shell_NotifyIcon(Modify, ref _icon);
        _icon.Flags &= ~16u;
    }

    private void OpenMenu()
    {
        var menu = CreatePopupMenu();
        AppendMenu(menu, 0, 1, "打开设置");
        AppendMenu(menu, 0, 2, Paused ? "恢复自动居中" : "暂停自动居中");
        AppendMenu(menu, 0, 3, "退出程序");
        GetCursorPos(out var point);
        SetForegroundWindow(_icon.Window);
        // TPM_RETURNCMD | TPM_RIGHTBUTTON
        var command = TrackPopupMenu(menu, 0x102, point.X, point.Y, 0, _icon.Window, 0);
        DestroyMenu(menu);
        PostMessage(_icon.Window, 0, 0, 0);

        switch (command)
        {
            case 1:
                _show();
                break;
            case 2:
                TogglePause();
                break;
            case 3:
                _host.DispatcherQueue.TryEnqueue(() => _quit());
                break;
        }
    }

    public void Dispose()
    {
        _retry.Stop();
        Hotkeys.Dispose();
        Shell_NotifyIcon(Delete, ref _icon);
        DestroyIcon(_icon.Icon);
        RemoveWindowSubclass(_icon.Window, _callback, 1);
        _host.Close();
    }
}
