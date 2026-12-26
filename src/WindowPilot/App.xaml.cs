using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32.SafeHandles;
using WindowPilot.Interop;
using WindowPilot.Services;

namespace WindowPilot;

public partial class App : Application
{
    private readonly string _instanceName = $"WindowPilot.{WindowsIdentity.GetCurrent().User}";
    private SafeWaitHandle? _instance;
    private TrayHost? _tray;
    private Window? _settings;
    private WindowController? _windows;
    private Window? _panel;
    private bool _quitting;
    private bool _resetting;
    private nint _panelTarget;
    private WindowMonitor? _monitor;
    private readonly Preferences _preferences = new();

    public App()
    {
        InitializeComponent();
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        var command = Environment.GetCommandLineArgs();
        bool installLaunch = false;
        if (command is [_, "--install-check" or "--install-startup" or "--install-launch", ..])
        {
            int expectedLength = command[1] == "--install-check" ? 4 : 3;
            if (command.Length != expectedLength || command[2] != WindowsIdentity.GetCurrent().User!.Value)
            {
                Environment.ExitCode = 1;
            }
            else
            {
                _preferences.Load();
                try
                {
                    if (command[1] == "--install-check")
                    {
                        // 与安装脚本约定：10 管理员，11 普通权限，12 仅使用原账户。
                        LoginTask.EnsureProtected(command[3]);
                        Environment.ExitCode = _preferences.Administrator ? 10 : 11;
                    }
                    else if (command[1] == "--install-startup")
                    {
                        await LoginTask.ChangeAsync(true, _preferences.Administrator);
                    }
                    else if (LoginTask.Elevated && !_preferences.Administrator)
                    {
                        LoginTask.StartAsDesktopUser("");
                    }
                    else
                    {
                        installLaunch = true;
                    }
                }
                catch (Exception ex) when (LoginTask.IsTaskError(ex))
                {
                    Environment.ExitCode = command[1] == "--install-check" ? 12 : 1;
                }
            }
            if (!installLaunch)
            {
                Exit();
                return;
            }
        }
        if (LoginTask.HandleCommand(command))
        {
            Exit();
            return;
        }

        // Local 命名空间限定登录会话，SID 区分同一会话中的不同用户。
        // 仅请求 SYNCHRONIZE，避免普通实例申请修改提升实例的互斥体。
        EventWaitHandle? restart;
        try
        {
            restart = await LoginTask.AnnounceRestartAsync(command);
        }
        catch (Exception ex) when (LoginTask.IsTaskError(ex))
        {
            Environment.ExitCode = 2;
            Exit();
            return;
        }
        using var ready = restart;
        if (command is [_, "--restart", ..] && ready == null)
        {
            Exit();
            return;
        }
        int error;
        for (int attempt = 0; ; attempt++)
        {
            _instance = Shell.CreateMutexEx(0, $@"Local\{_instanceName}", 0, 0x00100000);
            error = Marshal.GetLastPInvokeError();
            if (ready == null || error != 183 || attempt == 150) break;
            _instance.Dispose();
            await Task.Delay(100);
        }
        if (_instance.IsInvalid)
        {
            throw new Win32Exception(error);
        }
        else if (error != 183) // ERROR_ALREADY_EXISTS
        {
            if (!installLaunch) _preferences.Load();
            try
            {
                _preferences.AutoStart = LoginTask.Read().Enabled;
            }
            catch (Exception ex) when (LoginTask.IsTaskError(ex))
            {
                _preferences.LoginWarning = $"未能核对开机自启：{ex.Message}";
            }

            bool redirected = false;
            if (_preferences.Administrator && !LoginTask.Elevated)
            {
                _instance.Dispose();
                try
                {
                    LoginTask.StartElevated();
                    redirected = true;
                    Exit();
                }
                catch (Exception ex) when (LoginTask.IsTaskError(ex))
                {
                    _preferences.LoginWarning = $"本次以普通权限运行：{ex.Message}";
                    _instance = Shell.CreateMutexEx(0, $@"Local\{_instanceName}", 0, 0x00100000);
                    if (Marshal.GetLastPInvokeError() == 183)
                    {
                        TrayHost.ActivateExisting(_instanceName);
                        redirected = true;
                        Exit();
                    }
                }
            }
            if (!redirected)
            {
                StartResident();
                if (ready != null && _settings == null) ShowSettings();
            }
        }
        else
        {
            TrayHost.ActivateExisting(_instanceName);
            _instance.Dispose();
            Exit();
        }
    }

    private void StartResident()
    {
        _tray = new TrayHost(_instanceName, ShowSettings, Quit, _preferences);
        _windows = new WindowController(_preferences, _tray);
        _monitor = new WindowMonitor(_windows);
        _monitor.Destroyed += hwnd =>
        {
            if (_panelTarget == hwnd)
            {
                _panelTarget = 0;
                if (_panel?.Content != null) ReleaseView(_panel);
            }
        };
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

    // 复用合成宿主，避免每次创建 WinUI 窗口都留下新的 Composition 句柄。
    private Window CreateHost(string title)
    {
        var host = new Window { Title = title, SystemBackdrop = new MicaBackdrop() };
        host.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        host.AppWindow.Closing += (_, args) =>
        {
            if (!_quitting)
            {
                args.Cancel = true;
                if (!_resetting && host.Content != null) ReleaseView(host);
            }
        };
        return host;
    }

    private void ReleaseView(Window host)
    {
        if (host == _panel) _panelTarget = 0;
        // 弹出层属于宿主的 XamlRoot，单独卸载页面不会关闭它们。
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(host.Content.XamlRoot))
        {
            if (popup.Child is ContentDialog dialog) dialog.Hide();
            else popup.IsOpen = false;
        }
        host.AppWindow.Hide();
        ((IDisposable)host.Content).Dispose();
        host.Content = null;
        Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().TryEnqueue(
            Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
            () => GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false));
    }

    private void ShowSettings()
    {
        _settings ??= CreateHost("WindowPilot");
        if (_settings.Content is not MainWindow view)
        {
            view = new MainWindow(_settings, _preferences, _tray!.Hotkeys);
            _settings.Content = view;
        }

        view.BringToFront();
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
                await OpenPanelAsync();
                break;
            case Shortcut.Pause:
                _tray!.TogglePause();
                break;
        }
    }

    private async Task OpenPanelAsync()
    {
        if (_panel?.Content != null)
        {
            _panel.Activate();
        }
        else if (_panelTarget == 0)
        {
            // 在读取图标和创建面板之前固定目标，重复触发不会改为面板自身。
            var hwnd = NativeWindow.GetForegroundWindow();
            _panelTarget = hwnd;
            var target = await Task.Run(() => WindowCatalog.ReadAsync(hwnd));
            if (_panelTarget == hwnd && target is { Exists: true } && WindowController.IsApplication(hwnd, manual: true))
            {
                _panel ??= CreateHost("快捷尺寸面板");
                var view = new QuickPanel(_panel, _preferences, target, () => ReleaseView(_panel));
                _panel.Content = view;
                view.ShowAtTarget();
            }
            else if (_panelTarget == hwnd)
            {
                _panelTarget = 0;
                _tray!.Notify("当前窗口不可用，请选择其他应用窗口。");
            }
        }
    }

    internal async Task ResetAsync()
    {
        if (_preferences.PendingOperations > 0)
        {
            throw new InvalidOperationException("请等待自启设置或备份操作完成后再试。");
        }
        _resetting = true;
        try
        {
            await LoginTask.StartReplacementAsync(admin: true, restoreStartup: true);
            _preferences.AutoStart = true;
            _preferences.ClearLocalData();
        }
        finally
        {
            _resetting = false;
        }
        Quit();
    }

    internal async Task RestartAsync()
    {
        await LoginTask.StartReplacementAsync(_preferences.Administrator);
        Quit();
    }

    private void Quit()
    {
        _quitting = true;
        _panelTarget = 0;
        _monitor!.Dispose();
        if (_panel?.Content != null) ReleaseView(_panel);
        _panel?.Close();
        if (_settings?.Content != null) ReleaseView(_settings);
        _settings?.Close();
        _tray!.Dispose();
        _instance!.Dispose();
        Exit();
    }
}
