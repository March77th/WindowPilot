using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WindowPilot.Views;

internal static class AppDialog
{
    public static void OnChoiceChanged(this Segmented choices, Action changed)
    {
        choices.SelectionChanged += (_, args) =>
        {
            // 分段控件允许取消单选，但这些设置必须保留一个有效值。
            if (choices.SelectedIndex < 0) choices.SelectedItem = args.RemovedItems[0];
            else changed();
        };
    }

    public static Grid ChoiceRow(string label, Segmented choices)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(choices, 1);
        row.Children.Add(choices);
        return row;
    }

    public static void SetFixedSize(ContentDialog dialog, double width, double height)
    {
        dialog.Resources["ContentDialogMinWidth"] = dialog.Resources["ContentDialogMaxWidth"] = width;
        dialog.Resources["ContentDialogMinHeight"] = dialog.Resources["ContentDialogMaxHeight"] = height;
    }

    public static void ConfigureEditor(ContentDialog dialog, double width, double height)
    {
        SetFixedSize(dialog, width, height);
        // 让内容容器先接收焦点，按 Tab 再进入表单。
        var content = (FrameworkElement)dialog.Content;
        content.IsTabStop = true;
        content.UseSystemFocusVisuals = false;
        dialog.Opened += (_, _) => content.Focus(FocusState.Programmatic);
    }

    // WinUI 按 Primary、Secondary 从左到右排列，右侧操作作为默认按钮。
    public static ContentDialog Create(FrameworkElement owner, object title, object content, string confirm) => new()
    {
        XamlRoot = owner.XamlRoot, RequestedTheme = owner.ActualTheme,
        Title = title, Content = content,
        PrimaryButtonText = "取消", SecondaryButtonText = confirm,
        DefaultButton = ContentDialogButton.Secondary
    };
}
