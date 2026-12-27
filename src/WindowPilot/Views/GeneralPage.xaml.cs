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
        Startup.IsOn = settings.AutoStart;
        Startup.Toggled += OnLoginChanged;
    }

    private async void OnLoginChanged(object sender, RoutedEventArgs args)
    {
        if (!_updating)
        {
            _updating = true;
            _settings.PendingOperations++;
            Startup.IsEnabled = false;
            string? error = await _settings.ChangeLoginAsync(Startup.IsOn);
            Startup.IsOn = _settings.AutoStart;
            Status.Message = error ?? "";
            Status.IsOpen = error != null;
            Startup.IsEnabled = true;
            _settings.PendingOperations--;
            _updating = false;
            _refresh();
        }
    }
}
