using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using WindowPilot.Services;
using WindowPilot.Views;
using Windows.Graphics;

namespace WindowPilot;

public sealed partial class MainWindow : UserControl, IDisposable
{
    private readonly Window _host;
    private readonly Preferences _preferences;
    private readonly Hotkeys _hotkeys;

    internal MainWindow(Window host, Preferences preferences, Hotkeys hotkeys)
    {
        _preferences = preferences;
        _hotkeys = hotkeys;
        _host = host;
        InitializeComponent();

        // Windows App SDK 2.7.2 下延迟加载 ComboBox 后关窗可能崩溃，先在同一根节点完成初始化。
        var combo = new ComboBox { Width = 0, Height = 0, IsHitTestVisible = false };
        combo.Loaded += (_, _) => Root.Children.Remove(combo);
        Root.Children.Add(combo);
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated && PageHost.Content is HotkeysPage page)
        {
            page.EndRecording();
        }
    }

    internal void ReleasePage()
    {
        _preferences.Save();
        _host.AppWindow.Changed -= TrackBounds;
        _host.Activated -= OnActivated;
        PageHost.Content = null;
        Navigation.SelectedItem = null;
    }

    public void Dispose()
    {
        if (PageHost.Content != null) ReleasePage();
        Navigation.SelectionChanged -= OnSelectionChanged;
        Root.Children.Clear();
    }

    private void RestoreBounds()
    {
        var saved = _preferences.Bounds;
        var screen = saved == null ? DisplayArea.Primary :
            DisplayArea.GetFromPoint(new PointInt32(saved.X, saved.Y), DisplayAreaFallback.Nearest);
        var area = screen.WorkArea;
        // 宿主可能仍在另一块屏幕上，按目标屏的有效 DPI 恢复外框尺寸。
        PInvoke.GetDpiForMonitor((HMONITOR)Microsoft.UI.Win32Interop.GetMonitorFromDisplayId(screen.DisplayId), 0, out uint dpi, out _).ThrowOnFailure();
        double scale = dpi / 96d;
        int width = (int)Math.Min(Math.Round((saved?.WidthDip ?? 1200) * scale), area.Width);
        int height = (int)Math.Min(Math.Round((saved?.HeightDip ?? 800) * scale), area.Height);
        int x = saved?.X ?? area.X + (area.Width - width) / 2;
        int y = saved?.Y ?? area.Y + (area.Height - height) / 2;
        _host.AppWindow.MoveAndResize(new RectInt32(Math.Clamp(x, area.X, area.X + area.Width - width),
            Math.Clamp(y, area.Y, area.Y + area.Height - height), width, height));
    }

    private void TrackBounds(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if ((args.DidPositionChange || args.DidSizeChange) &&
            sender.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored })
        {
            double scale = PInvoke.GetDpiForWindow((HWND)WinRT.Interop.WindowNative.GetWindowHandle(_host)) / 96d;
            _preferences.Bounds = new(sender.Position.X, sender.Position.Y, sender.Size.Width / scale, sender.Size.Height / scale);
        }
    }

    internal void BringToFront()
    {
        bool firstShow = !_host.AppWindow.IsVisible;
        if (firstShow)
        {
            _host.Activated += OnActivated;
            UpdateWarning();
            Navigation.SelectedItem = Navigation.MenuItems.Concat(Navigation.FooterMenuItems)
                .OfType<NavigationViewItem>().FirstOrDefault(item => item.Tag is string page && page == _preferences.Page)
                ?? Navigation.MenuItems[0];
        }
        if (_host.AppWindow.Presenter is OverlappedPresenter presenter &&
            (presenter.State == OverlappedPresenterState.Minimized ||
             firstShow && presenter.State == OverlappedPresenterState.Maximized))
        {
            presenter.Restore();
        }

        _host.Activate();
        var hwnd = (HWND)WinRT.Interop.WindowNative.GetWindowHandle(_host);
        if (firstShow)
        {
            // 首次激活会应用系统初始位置，之后再恢复用户保存的坐标。
            RestoreBounds();
            // 设置窗口复用同一宿主，仅在重新显示时应用尺寸规则。
            var rule = _preferences.FindRule(Path.GetFileName(Environment.ProcessPath!), WindowCatalog.ClassName(hwnd), WindowCatalog.Title(hwnd));
            if (rule?.Maximize == true)
            {
                ((OverlappedPresenter)_host.AppWindow.Presenter).Maximize();
            }
            else if (rule != null)
            {
                WindowController.ResizeSettings(hwnd, rule);
            }
            _host.AppWindow.Changed += TrackBounds;
        }
        if (!PInvoke.SetForegroundWindow(hwnd))
        {
            // 后台启动没有前台权限时，通过任务栏提醒用户。
            PInvoke.FlashWindow(hwnd, true);
        }
    }

    private void UpdateWarning()
    {
        var recovery = _preferences.RecoveredFile is string file ? $"配置损坏，已恢复默认设置。原文件已保留为 {file}。" : null;
        Warning.Message = string.Join("\n", new[] { recovery, _preferences.Error, _preferences.LoginWarning, _hotkeys.Warning }
            .Where(text => !string.IsNullOrEmpty(text)));
        Warning.IsOpen = Warning.Message.Length > 0;
    }

    private async void OnItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer == ResetData)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
                Title = "确认重置？",
                Content = "将保留开机自启设置，其他设置恢复默认。窗口规则、名单、快捷键、尺寸预设及 WebDAV 连接和凭据将被清除。已导出的文件和云端备份会保留。\n\nWindowPilot 将自动重启并打开“常规”页。此操作无法撤销。",
                PrimaryButtonText = "确认重置", CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                sender.IsEnabled = false;
                try
                {
                    await ((App)Application.Current).ResetAsync();
                }
                catch (Exception ex) when (LoginTask.IsTaskError(ex))
                {
                    sender.IsEnabled = true;
                    Warning.Message = $"重置未完成：{LoginTask.Describe(ex)}";
                    Warning.IsOpen = true;
                    Scroller.ChangeView(null, 0, null, true);
                }
            }
        }
    }

    private void SetNavigationBusy(bool busy)
    {
        foreach (var item in Navigation.MenuItems.Concat(Navigation.FooterMenuItems).OfType<NavigationViewItem>())
            item.IsEnabled = !busy;
    }

    private void OnSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem item)
        {
            if (PageHost.Content != null && (string)item.Tag == "General")
            {
                _preferences.RefreshLogin();
                UpdateWarning();
            }
            _preferences.Page = (string)item.Tag;
            PageTitle.Text = (string)item.Content;
            PageHost.Content = _preferences.Page switch
            {
                "General" => new GeneralPage(_preferences, UpdateWarning),
                "Appearance" => new AppearancePage(_preferences, UpdateWarning),
                "Centering" => new CenteringPage(_preferences, UpdateWarning),
                "Rules" => new CenteringPage(_preferences, UpdateWarning, rules: true),
                "Panel" => new PanelPage(_preferences, UpdateWarning),
                "Hotkeys" => new HotkeysPage(_hotkeys, UpdateWarning),
                "Backup" => new BackupPage(_host.AppWindow.Id, _preferences, _hotkeys, UpdateWarning, SetNavigationBusy),
                "About" => new AboutPage(),
                _ => throw new InvalidOperationException()
            };
            Scroller.ChangeView(null, 0, null, true);
            if (sender.IsLoaded && sender.DisplayMode != NavigationViewDisplayMode.Expanded)
            {
                sender.IsPaneOpen = false;
            }
        }
    }
}
