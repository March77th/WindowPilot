using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowPilot.Services;

namespace WindowPilot.Views;

public sealed partial class GeneralPage : Page
{
    private readonly Preferences _settings;
    private bool _updating;

    internal GeneralPage(Preferences settings, Action<ElementTheme> onChanged)
    {
        InitializeComponent();
        _settings = settings;
        Startup.IsOn = settings.AutoStart;
        Administrator.IsChecked = settings.Administrator;
        Startup.Toggled += OnLoginChanged;
        Administrator.Click += OnLoginChanged;
        ThemePicker.SelectedItem = ThemePicker.Items.Cast<ComboBoxItem>()
            .First(item => (string)item.Tag == settings.Theme.ToString());
        ThemePicker.SelectionChanged += (_, _) =>
        {
            var selected = (ComboBoxItem)ThemePicker.SelectedItem;
            onChanged(Enum.Parse<ElementTheme>((string)selected.Tag));
        };
    }

    private async void OnLoginChanged(object sender, RoutedEventArgs args)
    {
        if (!_updating)
        {
            _updating = true;
            Startup.IsEnabled = Administrator.IsEnabled = false;
            bool changed = Administrator.IsChecked != _settings.Administrator;
            string? error = await _settings.ChangeLoginAsync(Startup.IsOn, Administrator.IsChecked == true);
            Startup.IsOn = _settings.AutoStart;
            Administrator.IsChecked = _settings.Administrator;
            Status.Severity = error == null ? InfoBarSeverity.Informational : InfoBarSeverity.Warning;
            Status.Message = error ?? "运行权限已更改，请从托盘退出后重新启动 WindowPilot。";
            Status.IsOpen = error != null || changed;
            Startup.IsEnabled = Administrator.IsEnabled = true;
            _updating = false;
        }
    }
}
