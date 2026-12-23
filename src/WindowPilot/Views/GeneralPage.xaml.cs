using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WindowPilot.Views;

public sealed partial class GeneralPage : Page
{
    public GeneralPage(ElementTheme theme, Action<ElementTheme> onChanged)
    {
        InitializeComponent();
        ThemePicker.SelectedItem = ThemePicker.Items.Cast<ComboBoxItem>()
            .First(item => (string)item.Tag == theme.ToString());
        ThemePicker.SelectionChanged += (_, _) =>
        {
            var selected = (ComboBoxItem)ThemePicker.SelectedItem;
            onChanged(Enum.Parse<ElementTheme>((string)selected.Tag));
        };
    }
}
