using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowPilot.Services;

namespace WindowPilot.Views;

public sealed partial class GeneralPage : Page
{
    private readonly Preferences _settings;
    private readonly Action _refresh;
    private bool _updating;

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
    }

    private async void OnLoginChanged(object sender, RoutedEventArgs args)
    {
        if (!_updating)
        {
            _updating = true;
            _settings.PendingOperations++;
            Startup.IsEnabled = Administrator.IsEnabled = false;
            string? error = await _settings.ChangeLoginAsync(Startup.IsOn, Administrator.IsOn);
            Startup.IsOn = _settings.AutoStart;
            Administrator.IsOn = _settings.Administrator;
            Status.Message = error ?? "";
            Status.IsOpen = error != null;
            Startup.IsEnabled = Administrator.IsEnabled = true;
            _settings.PendingOperations--;
            _updating = false;
            _refresh();
        }
    }
}
