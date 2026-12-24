using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowPilot.Interop;
using WindowPilot.Services;
using WindowPilot.Views;
using Windows.Graphics;

namespace WindowPilot;

public sealed partial class MainWindow : Window
{
    private readonly Preferences _preferences;
    private readonly Hotkeys _hotkeys;

    internal MainWindow(Preferences preferences, Hotkeys hotkeys)
    {
        _preferences = preferences;
        _hotkeys = hotkeys;
        InitializeComponent();

        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        Closed += OnClosed;
        Activated += OnActivated;

        ApplyTheme();

        Navigation.SelectedItem = Navigation.MenuItems.Concat(Navigation.FooterMenuItems)
            .OfType<NavigationViewItem>().FirstOrDefault(item => (string)item.Tag == preferences.Page)
            ?? Navigation.MenuItems[0];
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated && PageHost.Content is HotkeysPage page)
        {
            page.EndRecording();
        }
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _preferences.Save();
        AppWindow.Changed -= TrackBounds;
        Activated -= OnActivated;
        Closed -= OnClosed;

        Navigation.SelectionChanged -= OnSelectionChanged;
        PageHost.Content = null;
        Root.Children.Clear();

        SystemBackdrop = null;
        Content = null;
    }

    private void RestoreBounds()
    {
        var saved = _preferences.Bounds;
        var screen = saved == null ? DisplayArea.Primary :
            DisplayArea.GetFromRect(new RectInt32(saved.X, saved.Y, saved.Width, saved.Height), DisplayAreaFallback.Nearest);
        var area = screen.WorkArea;
        double scale = Shell.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96d;
        int width = Math.Min(saved?.Width ?? (int)(980 * scale), area.Width);
        int height = Math.Min(saved?.Height ?? (int)(680 * scale), area.Height);
        int x = saved?.X ?? area.X + (area.Width - width) / 2;
        int y = saved?.Y ?? area.Y + (area.Height - height) / 2;
        AppWindow.MoveAndResize(new RectInt32(Math.Clamp(x, area.X, area.X + area.Width - width),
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
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
        {
            presenter.Restore();
        }

        bool firstShow = !AppWindow.IsVisible;
        Activate();
        if (firstShow)
        {
            // 首次激活会应用系统初始位置，之后再恢复用户保存的坐标。
            RestoreBounds();
            AppWindow.Changed += TrackBounds;
        }
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (!Shell.SetForegroundWindow(hwnd))
        {
            // 后台启动没有前台权限时，通过任务栏提醒用户。
            Shell.FlashWindow(hwnd, true);
        }
    }

    private void ApplyTheme()
    {
        Root.RequestedTheme = _preferences.Theme;
        UpdateWarning();
    }

    private void UpdateWarning()
    {
        Warning.Message = _preferences.Error ?? _preferences.LoginWarning ?? _hotkeys.Warning ?? "";
        Warning.IsOpen = Warning.Message.Length > 0;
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
                "General" => new GeneralPage(_preferences, theme =>
                {
                    _preferences.Theme = theme;
                    _preferences.Save();
                    ApplyTheme();
                }),
                "Centering" => new CenteringPage(_preferences, UpdateWarning),
                "Rules" => new CenteringPage(_preferences, UpdateWarning, rules: true),
                "Panel" => new PanelPage(_preferences, UpdateWarning),
                "Hotkeys" => new HotkeysPage(_hotkeys, UpdateWarning),
                "Backup" => new BackupPage(AppWindow.Id, _preferences, _hotkeys, ApplyTheme),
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
