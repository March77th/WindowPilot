using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowPilot.Interop;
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
        _host.Activated += OnActivated;

        RefreshStatus();

        Navigation.SelectedItem = Navigation.MenuItems.Concat(Navigation.FooterMenuItems)
            .OfType<NavigationViewItem>().FirstOrDefault(item => item.Tag is string page && page == preferences.Page)
            ?? Navigation.MenuItems[0];
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated && PageHost.Content is HotkeysPage page)
        {
            page.EndRecording();
        }
    }

    public void Dispose()
    {
        _preferences.Save();
        _host.AppWindow.Changed -= TrackBounds;
        _host.Activated -= OnActivated;

        Navigation.SelectionChanged -= OnSelectionChanged;
        PageHost.Content = null;
        Root.Children.Clear();
    }

    private void RestoreBounds()
    {
        var saved = _preferences.Bounds;
        var screen = saved == null ? DisplayArea.Primary :
            DisplayArea.GetFromRect(new RectInt32(saved.X, saved.Y, saved.Width, saved.Height), DisplayAreaFallback.Nearest);
        var area = screen.WorkArea;
        double scale = Shell.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(_host)) / 96d;
        int width = Math.Min(saved?.Width ?? (int)(980 * scale), area.Width);
        int height = Math.Min(saved?.Height ?? (int)(680 * scale), area.Height);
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
            _preferences.Bounds = new(sender.Position.X, sender.Position.Y, sender.Size.Width, sender.Size.Height);
        }
    }

    internal void BringToFront()
    {
        bool firstShow = !_host.AppWindow.IsVisible;
        if (_host.AppWindow.Presenter is OverlappedPresenter presenter &&
            (presenter.State == OverlappedPresenterState.Minimized ||
             firstShow && presenter.State == OverlappedPresenterState.Maximized))
        {
            presenter.Restore();
        }

        _host.Activate();
        if (firstShow)
        {
            // 首次激活会应用系统初始位置，之后再恢复用户保存的坐标。
            RestoreBounds();
            _host.AppWindow.Changed += TrackBounds;
        }
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_host);
        if (!Shell.SetForegroundWindow(hwnd))
        {
            // 后台启动没有前台权限时，通过任务栏提醒用户。
            Shell.FlashWindow(hwnd, true);
        }
    }

    private void RefreshStatus()
    {
        RestartMessage.Text = "重启 WindowPilot 后应用新的运行权限。";
        RestartNotice.Visibility = _preferences.Administrator != LoginTask.Elevated ? Visibility.Visible : Visibility.Collapsed;
        UpdateWarning();
    }

    private async void Restart(object sender, RoutedEventArgs args)
    {
        RestartButton.IsEnabled = false;
        Navigation.IsEnabled = false;
        try
        {
            await ((App)Application.Current).RestartAsync();
        }
        catch (Exception ex) when (LoginTask.IsTaskError(ex))
        {
            RestartMessage.Text = ex is System.ComponentModel.Win32Exception { NativeErrorCode: 1223 }
                ? "已取消授权，当前实例继续运行。" : ex.Message;
            RestartButton.IsEnabled = Navigation.IsEnabled = true;
        }
    }

    private void UpdateWarning()
    {
        Warning.Message = _preferences.Error ?? _preferences.LoginWarning ?? _hotkeys.Warning ?? "";
        Warning.IsOpen = Warning.Message.Length > 0;
    }

    private async void OnItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer == ResetData)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
                Title = "重置所有用户数据？",
                Content = "将清除当前用户的所有本机设置、窗口规则、尺寸预设、快捷键和 WebDAV 连接及凭据，并移除开机自启任务。\n\n已导出的文件和云端备份会保留。重置后 WindowPilot 将退出，下次启动时恢复默认设置。此操作无法撤销。",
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
                    Warning.Message = ex is System.ComponentModel.Win32Exception { NativeErrorCode: 1223 }
                        ? "已取消授权，未重置用户数据。" : $"重置未完成：{ex.Message}";
                    Warning.IsOpen = true;
                    Scroller.ChangeView(null, 0, null, true);
                }
            }
        }
    }

    private void OnSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem item)
        {
            if (_preferences.Page != (string)item.Tag)
            {
                _preferences.Page = (string)item.Tag;
                _preferences.Save();
                UpdateWarning();
            }
            sender.Header = item.Content;
            PageHost.Content = _preferences.Page switch
            {
                "General" => new GeneralPage(_preferences, RefreshStatus),
                "Centering" => new CenteringPage(_preferences, UpdateWarning),
                "Rules" => new CenteringPage(_preferences, UpdateWarning, rules: true),
                "Panel" => new PanelPage(_preferences, UpdateWarning),
                "Hotkeys" => new HotkeysPage(_hotkeys, UpdateWarning),
                "Backup" => new BackupPage(_host.AppWindow.Id, _preferences, _hotkeys, RefreshStatus),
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
