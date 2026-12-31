using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;
using WindowPilot.Services;
using WindowPilot.Views;

namespace WindowPilot;

public partial class App : Application
{
    private readonly string _instanceName = $"WindowPilot.{WindowsIdentity.GetCurrent().User}";
    private SafeFileHandle? _instance;
    private TrayHost? _tray;
    private Window? _settings;
    private Window? _panel;
    private DesktopNotice? _notice;
    private bool _quitting;
    private bool _resetting;
    private HWND _panelTarget;
    private WindowController _controller = null!;
    private WindowMonitor? _monitor;
    private Preferences _preferences = null!;

    public App()
    {
        InitializeComponent();
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        var command = Environment.GetCommandLineArgs();
        string? startupError = null;
        try
        {
            if (!LoginTask.IsSessionUser())
                throw new InvalidOperationException("请使用当前登录账户的管理员权限启动 WindowPilot。");
            if (command is [_, "--install-startup"])
            {
                // 仅注册自启，不初始化常驻窗口和用户配置。
                await Task.Run(() => LoginTask.Change(true));
                Exit();
                return;
            }
            else if (command is [_, "--startup"] or [_, "--startup", "--silent"])
            {
                try { await Task.Run(() => LoginTask.Change(true)); }
                catch (Exception ex) when (LoginTask.IsTaskError(ex))
                {
                    startupError = $"开机自启设置失败：{LoginTask.Describe(ex)}";
                }
            }
        }
        catch (Exception ex) when (LoginTask.IsTaskError(ex))
        {
            Environment.ExitCode = 1;
            if (command is [_] or [_, "--startup"]) PInvoke.MessageBox(default, LoginTask.Describe(ex), "WindowPilot", MESSAGEBOX_STYLE.MB_ICONERROR);
            Exit();
            return;
        }

        bool restarting = LoginTask.AnnounceRestart(command);
        if (command is [_, "--restart", ..] && !restarting)
        {
            Exit();
            return;
        }
        int error;
        for (int attempt = 0; ; attempt++)
        {
            _instance = PInvoke.CreateMutexEx(null, $@"Local\{_instanceName}", 0, 0x00100000);
            error = Marshal.GetLastPInvokeError();
            if (!restarting || error != 183 || attempt == 150) break;
            _instance.Dispose();
            await Task.Delay(100);
        }
        if (_instance.IsInvalid)
        {
            throw new Win32Exception(error);
        }
        else if (error != 183) // ERROR_ALREADY_EXISTS
        {
            _preferences = Preferences.Load();
            _preferences.ThemeChanged += () =>
            {
                if (_settings != null) ApplyTheme(_settings);
                if (_panel != null) ApplyTheme(_panel);
            };
            _preferences.MaterialChanged += () =>
            {
                if (_settings != null) ApplyMaterial(_settings);
                if (_panel != null) ApplyMaterial(_panel);
            };
            bool previous = _preferences.AutoStart;
            _preferences.RefreshLogin();
            _preferences.LoginWarning ??= startupError;
            if (_preferences.FirstLaunch || previous != _preferences.AutoStart) _preferences.Save();
            StartResident();
            if (_preferences.FirstLaunch || _preferences.Error != null || restarting || startupError != null)
                ShowSettings();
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
        _tray = new TrayHost(_instanceName, OpenFromTray, Quit, _preferences);
        _controller = new WindowController(_preferences);
        _monitor = new WindowMonitor(_controller);
        _monitor.Destroyed += ClosePanelForTarget;
        _tray.Hotkeys.Pressed += OnShortcut;
        _tray.Hotkeys.Register();
        if (_tray.Hotkeys.Warning != null)
        {
            Notify(_tray.Hotkeys.Warning);
        }
    }

    private void Notify(string message, HWND target = default, InfoBarSeverity severity = InfoBarSeverity.Warning)
    {
        _notice ??= new DesktopNotice();
        _notice.Show(message, target.IsNull ? PInvoke.GetForegroundWindow() : target, severity);
    }

    private void ApplyMaterial(Window host)
    {
        // 纯色底板随窗口主题变化，避免系统浅色时深色窗口露出白底。
        var root = (Grid)((UserControl)host.Content).Content;
        root.Style = _preferences.Material == WindowMaterial.Solid ? (Style)Resources["SolidWindowStyle"] : null;
        host.SystemBackdrop = _preferences.Material switch
        {
            WindowMaterial.Acrylic => new DesktopAcrylicBackdrop(),
            WindowMaterial.Mica => new MicaBackdrop(),
            WindowMaterial.Solid => null,
            _ => throw new InvalidOperationException()
        };
    }

    private void ApplyTheme(Window host)
    {
        // Default 由 WinUI 跟随 Windows 应用模式。
        ((FrameworkElement)host.Content).RequestedTheme = _preferences.Theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            AppTheme.System => ElementTheme.Default,
            _ => throw new InvalidOperationException()
        };
    }

    private static void UpdateCaptionButtons(Window host, ElementTheme theme)
    {
        var buttons = host.AppWindow.TitleBar;
        var color = theme == ElementTheme.Dark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
        buttons.ButtonForegroundColor = buttons.ButtonHoverForegroundColor = buttons.ButtonPressedForegroundColor = color;
        color.A = 128;
        buttons.ButtonInactiveForegroundColor = color;
        color.A = 24;
        buttons.ButtonHoverBackgroundColor = color;
        color.A = 16;
        buttons.ButtonPressedBackgroundColor = color;
    }

    private void ConfigureWindow(Window host, TitleBar bar)
    {
        ApplyTheme(host);
        ApplyMaterial(host);
        bar.ActualThemeChanged += (_, _) => UpdateCaptionButtons(host, bar.ActualTheme);
        UpdateCaptionButtons(host, bar.ActualTheme);
        bar.Title = host.Title;
        bar.IconSource = new BitmapIconSource
        {
            UriSource = new Uri("ms-appx:///Assets/AppIcon.ico"),
            ShowAsMonochrome = false
        };
        host.SetTitleBar(bar);
    }

    // 复用合成宿主，避免每次创建 WinUI 窗口都留下新的 Composition 句柄。
    private Window CreateHost(string title)
    {
        var host = new Window { Title = title, ExtendsContentIntoTitleBar = true };
        host.AppWindow.TitleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        host.AppWindow.TitleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        host.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        host.AppWindow.Closing += (_, args) =>
        {
            if (!_quitting)
            {
                args.Cancel = true;
                if (host == _settings && _preferences.BackupBusy)
                    Notify("请先完成或取消当前操作。");
                else if (!_resetting && host.Content != null) ReleaseView(host);
            }
        };
        return host;
    }

    private void ClosePanelForTarget(HWND hwnd)
    {
        if (_panelTarget == hwnd)
        {
            _panelTarget = default;
            if (_panel?.Content != null) ReleaseView(_panel);
        }
    }

    private void ReleaseView(Window host)
    {
        if (host.Content is QuickPanel panel)
        {
            _panelTarget = default;
            panel.CancelPending();
        }
        else if (!_panelTarget.IsNull)
        {
            // 设置宿主只隐藏，外部窗口监听不会收到销毁事件。
            ClosePanelForTarget((HWND)WinRT.Interop.WindowNative.GetWindowHandle(host));
        }
        // 弹出层属于宿主的 XamlRoot，单独卸载页面不会关闭它们。
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(host.Content.XamlRoot))
        {
            if (popup.Child is ContentDialog dialog) dialog.Hide();
            else popup.IsOpen = false;
        }
        host.AppWindow.Hide();
        if (_quitting)
        {
            ((IDisposable)host.Content).Dispose();
            host.Content = null;
        }
        else if (host.Content is MainWindow settings)
            settings.ReleasePage();
    }

    private void OpenFromTray()
    {
        if (_settings?.AppWindow.IsVisible != true && _preferences.Page == "General")
            _preferences.RefreshLogin();
        ShowSettings();
    }

    private void ShowSettings()
    {
        _settings ??= CreateHost("WindowPilot");
        if (_settings.Content is not MainWindow view)
        {
            view = new MainWindow(_settings, _preferences, _tray!.Hotkeys);
            _settings.Content = view;
            ConfigureWindow(_settings, view.Caption);
        }

        view.BringToFront(_controller);
    }

    private async void OnShortcut(Shortcut action)
    {
        var target = PInvoke.GetForegroundWindow();
        _monitor!.CancelPending(target);
        switch (action)
        {
            case Shortcut.Center:
                if (!await WindowController.CenterAsync(target))
                {
                    Notify("当前窗口不支持居中或拒绝了移动请求。", target);
                }
                break;
            case Shortcut.Panel:
                await OpenPanelAsync(target);
                break;
        }
    }

    private async Task OpenPanelAsync(HWND hwnd)
    {
        if (_panel?.AppWindow.IsVisible == true)
        {
            _panel.Activate();
        }
        else if (_panelTarget.IsNull)
        {
            // 在读取图标和创建面板之前固定目标，重复触发不会改为面板自身。
            _panelTarget = hwnd;
            var settingsWindow = _settings == null ? default : (HWND)WinRT.Interop.WindowNative.GetWindowHandle(_settings);
            var target = await Task.Run(() => WindowCatalog.ReadAsync(hwnd, settingsWindow));
            if (_panelTarget == hwnd && target is { Exists: true } && WindowController.IsApplication(hwnd, manual: true))
            {
                if (_panel == null)
                {
                    _panel = CreateHost("快捷面板");
                    var panel = new QuickPanel(_panel, _preferences, () => ReleaseView(_panel), Notify);
                    _panel.Content = panel;
                    ConfigureWindow(_panel, panel.Caption);
                }
                ((QuickPanel)_panel.Content).ShowAtTarget(target);
            }
            else if (_panelTarget == hwnd)
            {
                _panelTarget = default;
                Notify("当前窗口不可用，请选择其他应用窗口。", hwnd);
            }
        }
    }

    internal async Task ResetAsync()
    {
        if (_preferences.BackupBusy)
        {
            throw new InvalidOperationException("请等待备份操作完成后再试。");
        }
        _resetting = true;
        try
        {
            await _preferences.ClearLocalDataAsync();
        }
        finally
        {
            _resetting = false;
        }
        Quit();
    }

    private void Quit()
    {
        if (_resetting)
        {
            Notify("请先完成或取消当前操作，再退出程序。");
            return;
        }
        _quitting = true;
        _panelTarget = default;
        _monitor!.Dispose();
        if (_panel?.Content != null) ReleaseView(_panel);
        _notice?.Close();
        _panel?.Close();
        if (_settings?.Content != null) ReleaseView(_settings);
        _settings?.Close();
        _tray!.Dispose();
        _instance!.Dispose();
        Exit();
    }
}
