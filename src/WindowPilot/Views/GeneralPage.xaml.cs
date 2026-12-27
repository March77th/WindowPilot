using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowPilot.Services;

namespace WindowPilot.Views;

public sealed partial class GeneralPage : Page
{
    private readonly Preferences _settings;
    private readonly Action _refresh;
    private readonly Action<bool> _setNavigationBusy;

    internal GeneralPage(Preferences settings, Action refresh, Action<bool> setNavigationBusy)
    {
        InitializeComponent();
        _settings = settings;
        _refresh = refresh;
        _setNavigationBusy = setNavigationBusy;
        Startup.Loaded += StateSwitch.AlignLeft;
        Startup.IsOn = settings.AutoStart;
        Startup.Toggled += OnLoginChanged;
    }

    private async void OnLoginChanged(object sender, RoutedEventArgs args)
    {
        if (Startup.IsEnabled)
        {
            _settings.PendingOperations++;
            _setNavigationBusy(true);
            Startup.IsEnabled = false;
            try
            {
                string? error = await _settings.ChangeLoginAsync(Startup.IsOn);
                Startup.IsOn = _settings.AutoStart;
                Status.Message = error ?? "";
                Status.IsOpen = error != null;
                _refresh();
            }
            finally
            {
                Startup.IsEnabled = true;
                _setNavigationBusy(false);
                _settings.PendingOperations--;
            }
        }
    }
}
