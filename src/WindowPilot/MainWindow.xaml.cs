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

    internal MainWindow(Preferences preferences)
    {
        _preferences = preferences;
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var scale = Shell.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96d;
        int width = Math.Min((int)(980 * scale), area.Width);
        int height = Math.Min((int)(680 * scale), area.Height);
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2,
            area.Y + (area.Height - height) / 2, width, height));

        Root.ActualThemeChanged += (_, _) => UpdateCaption();
        ApplyTheme();
        UpdateCaption();
        Navigation.SelectedItem = Navigation.MenuItems.Concat(Navigation.FooterMenuItems)
            .OfType<NavigationViewItem>().First(item => (string)item.Tag == preferences.Page);
    }

    internal void BringToFront()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
        {
            presenter.Restore();
        }

        Activate();
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (!Shell.SetForegroundWindow(hwnd))
        {
            // 后台启动没有前台权限时，通过任务栏提醒用户。
            Shell.FlashWindow(hwnd, true);
        }
    }

    private void UpdateCaption()
    {
        AppWindow.TitleBar.ButtonForegroundColor = Root.ActualTheme == ElementTheme.Dark
            ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
    }

    private void ApplyTheme()
    {
        Root.RequestedTheme = _preferences.Theme;
        Warning.Message = _preferences.Error ?? "";
        Warning.IsOpen = _preferences.Error != null;
    }

    private void OnSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem item)
        {
            _preferences.Page = (string)item.Tag;
            sender.Header = item.Content;
            PageHost.Content = _preferences.Page switch
            {
                "General" => new GeneralPage(_preferences.Theme, theme =>
                {
                    _preferences.Save(theme);
                    ApplyTheme();
                }),
                "Centering" => new CenteringPage(),
                "Rules" => new RulesPage(),
                "Panel" => new PanelPage(),
                "Hotkeys" => new HotkeysPage(),
                "Backup" => new BackupPage(),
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
