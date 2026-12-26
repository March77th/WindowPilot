using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using WindowPilot.Services;

namespace WindowPilot.Views;

public sealed partial class GeneralPage : Page
{
    private readonly Preferences _settings;
    private readonly Action _refresh;
    private bool _updating;
    private static readonly ElementTheme[] Themes = [ElementTheme.Light, ElementTheme.Dark, ElementTheme.Default];

    internal GeneralPage(Preferences settings, Action refresh)
    {
        InitializeComponent();
        _settings = settings;
        _refresh = refresh;
        Startup.Loaded += StateSwitch.AlignLeft;
        Administrator.Loaded += StateSwitch.AlignLeft;
        Startup.IsOn = settings.AutoStart;
        Administrator.IsOn = settings.Administrator;
        Startup.Toggled += OnLoginChanged;
        Administrator.Toggled += OnLoginChanged;
        ThemePicker.Value = Array.IndexOf(Themes, settings.Theme);
        ThemePicker.ValueChanged += (_, args) =>
        {
            settings.Theme = Themes[(int)args.NewValue];
            settings.Save();
            refresh();
        };
    }

    private void ChooseTheme(object sender, TappedRoutedEventArgs args) =>
        ThemePicker.Value = int.Parse((string)((TextBlock)sender).Tag);

    private async void OnLoginChanged(object sender, RoutedEventArgs args)
    {
        if (!_updating)
        {
            _updating = true;
            Startup.IsEnabled = Administrator.IsEnabled = false;
            string? error = await _settings.ChangeLoginAsync(Startup.IsOn, Administrator.IsOn);
            Startup.IsOn = _settings.AutoStart;
            Administrator.IsOn = _settings.Administrator;
            Status.Message = error ?? "";
            Status.IsOpen = error != null;
            Startup.IsEnabled = Administrator.IsEnabled = true;
            _updating = false;
            _refresh();
        }
    }
}
