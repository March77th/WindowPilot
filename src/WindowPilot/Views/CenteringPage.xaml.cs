using Microsoft.UI.Xaml.Controls;
using WindowPilot.Services;

namespace WindowPilot.Views;

public sealed partial class CenteringPage : Page
{
    internal CenteringPage(Preferences preferences, Action updateWarning)
    {
        InitializeComponent();
        var options = preferences.Centering;
        EnabledSwitch.IsOn = options.Enabled;
        Threshold.Text = options.FilterSmall ? $"{options.Threshold}%" : "关";
        DisplayName.Text = preferences.Display switch
        {
            "original" => "原屏",
            "primary" => "主屏",
            "cursor" => "鼠标所在屏",
            _ => preferences.Display
        };
        EnabledSwitch.Toggled += (_, _) =>
        {
            options.Enabled = EnabledSwitch.IsOn;
            preferences.Save();
            updateWarning();
        };
    }
}
