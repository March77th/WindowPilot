using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;
using static Windows.Win32.PInvoke;
using static Windows.Win32.UI.Shell.NOTIFY_ICON_DATA_FLAGS;
using static Windows.Win32.UI.Shell.NOTIFY_ICON_MESSAGE;
using static Windows.Win32.UI.WindowsAndMessaging.TRACK_POPUP_MENU_FLAGS;

namespace WindowPilot.Services;

internal sealed class TrayHost : IDisposable
{
    private const uint TrayMessage = WM_APP + 1;
    private readonly DestroyIconSafeHandle _image = ExtractIcon(Environment.ProcessPath!, 0);
    private static readonly uint ShowMessage = RegisterWindowMessage("WindowPilot.ShowSettings");
    private static readonly uint QuitMessage = RegisterWindowMessage("WindowPilot.QuitForUninstall");
    private readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    // 不激活宿主，保留 WinUI 消息循环及接收广播所需的顶层 HWND。
    private readonly Window _host = new();
    private readonly SUBCLASSPROC _callback;
    private readonly Action _show;
    private readonly Action _quit;
    private NOTIFYICONDATAW _icon;
    public Hotkeys Hotkeys { get; }
    private readonly DispatcherTimer _retry = new() { Interval = TimeSpan.FromSeconds(2) };

    public TrayHost(string name, Action show, Action quit, Preferences preferences)
    {
        _show = show;
        _quit = quit;
        _host.AppWindow.IsShownInSwitchers = false;
        _callback = HandleMessage;
        var hwnd = (HWND)WinRT.Interop.WindowNative.GetWindowHandle(_host);
        Hotkeys = new Hotkeys(hwnd, preferences);
        SetWindowSubclass(hwnd, _callback, 1, 0);
        ChangeWindowMessageFilterEx(hwnd, _taskbarCreated, WINDOW_MESSAGE_FILTER_ACTION.MSGFLT_ALLOW);
        _icon = new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = hwnd, uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = TrayMessage,
            hIcon = (HICON)_image.DangerousGetHandle(),
            szTip = "WindowPilot · 运行中"
        };
        _retry.Tick += (_, _) => RegisterIcon();
        RegisterIcon();
        _host.Title = name;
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

    private LRESULT HandleMessage(HWND hwnd, uint message, WPARAM wParam, LPARAM lParam, nuint id, nuint data)
    {
        if (message == WM_HOTKEY)
        {
            Hotkeys.Dispatch((int)wParam.Value);
        }
        else if (message == QuitMessage)
        {
            _host.DispatcherQueue.TryEnqueue(() => _quit());
        }
        else if (message == _taskbarCreated)
        {
            RegisterIcon();
        }
        else if (message == ShowMessage || (message == TrayMessage && lParam.Value == WM_LBUTTONUP))
        {
            _host.DispatcherQueue.TryEnqueue(() => _show());
        }
        else if (message == TrayMessage && lParam.Value == WM_RBUTTONUP)
        {
            OpenMenu();
        }

        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    private void RegisterIcon()
    {
        // 登录或资源管理器重启时，通知区域可能尚未就绪。
        if (Shell_NotifyIcon(NIM_ADD, _icon) || Shell_NotifyIcon(NIM_MODIFY, _icon))
        {
            _retry.Stop();
        }
        else
        {
            _retry.Start();
        }
    }

    public void Notify(string message)
    {
        _icon.uFlags |= NIF_INFO;
        _icon.szInfoTitle = "WindowPilot";
        _icon.szInfo = message.AsSpan(0, Math.Min(message.Length, 255));
        Shell_NotifyIcon(NIM_MODIFY, _icon);
        _icon.uFlags &= ~NIF_INFO;
    }

    private void OpenMenu()
    {
        using var menu = CreatePopupMenu_SafeHandle();
        AppendMenu(menu, 0, 1, "打开设置");
        AppendMenu(menu, 0, 2, "退出程序");
        GetCursorPos(out var point);
        SetForegroundWindow(_icon.hWnd);
        // TPM_RETURNCMD 通过 BOOL 的原始数值返回菜单项 ID。
        int command = TrackPopupMenu(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON, point.X, point.Y, _icon.hWnd, null).Value;
        PostMessage(_icon.hWnd, 0, 0, 0);

        switch (command)
        {
            case 1:
                _show();
                break;
            case 2:
                _host.DispatcherQueue.TryEnqueue(() => _quit());
                break;
        }
    }

    public void Dispose()
    {
        _retry.Stop();
        Hotkeys.Dispose();
        Shell_NotifyIcon(NIM_DELETE, _icon);
        _image.Dispose();
        RemoveWindowSubclass(_icon.hWnd, _callback, 1);
        _host.Close();
    }
}
