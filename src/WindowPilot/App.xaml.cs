using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.UI.Xaml;
using Microsoft.Win32.SafeHandles;
using WindowPilot.Interop;
using WindowPilot.Services;

namespace WindowPilot;

public partial class App : Application
{
    private readonly string _instanceName = $"WindowPilot.{WindowsIdentity.GetCurrent().User}";
    private SafeWaitHandle? _instance;
    private TrayHost? _tray;
    private MainWindow? _settings;
    private WindowController? _windows;
    private WindowMonitor? _monitor;
    private readonly Preferences _preferences = new();

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Local 命名空间限定登录会话，SID 区分同一会话中的不同用户。
        // 仅请求 SYNCHRONIZE，避免普通实例申请修改提升实例的互斥体。
        _instance = Shell.CreateMutexEx(0, $@"Local\{_instanceName}", 0, 0x00100000);
        int error = Marshal.GetLastPInvokeError();
        if (_instance.IsInvalid)
        {
            throw new Win32Exception(error);
        }
        else if (error != 183) // ERROR_ALREADY_EXISTS
        {
            _preferences.Load();
            _tray = new TrayHost(_instanceName, ShowSettings, Quit, _preferences);
            _windows = new WindowController(_preferences, _tray);
            _monitor = new WindowMonitor(_windows);
            _tray.Hotkeys.Pressed += OnShortcut;
            _tray.Hotkeys.Apply(_preferences.Bindings, startup: true);
            if (_preferences.FirstLaunch || _preferences.Error != null)
            {
                ShowSettings();
            }
            else if (_tray.Hotkeys.Warning != null)
            {
                _tray.Notify(_tray.Hotkeys.Warning);
            }
        }
        else
        {
            TrayHost.ActivateExisting(_instanceName);
            _instance.Dispose();
            Exit();
        }
    }

    private void ShowSettings()
    {
        if (_settings == null)
        {
            _settings = new MainWindow(_preferences, _tray!.Hotkeys);
            _settings.Closed += (_, _) => _settings = null;
        }

        _settings.BringToFront();
    }

    private async void OnShortcut(Shortcut action)
    {
        switch (action)
        {
            case Shortcut.Center:
                if (!await _windows!.CenterForegroundAsync())
                {
                    _tray!.Notify("当前窗口不支持居中或拒绝了移动请求。");
                }
                break;
            case Shortcut.Panel:
                _tray!.Notify("快捷尺寸面板尚未启用。");
                break;
            case Shortcut.Pause:
                _tray!.TogglePause();
                break;
        }
    }

    private void Quit()
    {
        _monitor!.Dispose();
        _settings?.Close();
        _tray!.Dispose();
        _instance!.Dispose();
        Exit();
    }
}
