using Microsoft.UI.Xaml.Controls;
using WindowPilot.Services;

namespace WindowPilot.Views;

public sealed partial class AppearancePage : Page
{
    internal AppearancePage(Preferences preferences, Action updateWarning)
    {
        InitializeComponent();
        ThemeChoice.SelectedIndex = (int)preferences.Theme;
        ThemeChoice.OnChoiceChanged(() =>
        {
            preferences.ChangeTheme((AppTheme)ThemeChoice.SelectedIndex);
            ThemeChoice.SelectedIndex = (int)preferences.Theme;
            updateWarning();
        });

        Material.SelectedIndex = (int)preferences.Material;
        Material.SelectionChanged += (_, _) =>
        {
            preferences.ChangeMaterial((WindowMaterial)Material.SelectedIndex);
            Material.SelectedIndex = (int)preferences.Material;
            updateWarning();
        };
    }
}
