using System.Windows.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace WindowPilot.Views;

internal static class ConfirmFlyout
{
    public static void Show(Button anchor, string message, string action, ICommand command, object? parameter = null)
    {
        var cancel = new Button { Content = "取消", HorizontalAlignment = HorizontalAlignment.Stretch };
        var confirm = new Button
        {
            Content = action,
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var buttons = new Grid { ColumnSpacing = 8 };
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(confirm, 1);
        buttons.Children.Add(cancel);
        buttons.Children.Add(confirm);
        var flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.TopEdgeAlignedRight,
            Content = new StackPanel
            {
                Spacing = 12,
                Children = { new TextBlock { Text = message }, buttons }
            }
        };

        flyout.Opened += (_, _) => confirm.Focus(FocusState.Programmatic);
        cancel.Click += (_, _) => flyout.Hide();
        confirm.Click += (_, _) =>
        {
            flyout.Hide();
            command.Execute(parameter);
        };
        flyout.ShowAt(anchor);
    }
}
