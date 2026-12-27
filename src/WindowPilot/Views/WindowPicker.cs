using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using WindowPilot.Core;
using WindowPilot.Services;

namespace WindowPilot.Views;

internal static class WindowPicker
{
    public static FrameworkElement Identity(WindowMatch match, string details)
    {
        var row = new Grid { ColumnSpacing = 12, VerticalAlignment = VerticalAlignment.Center };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        if (match.Icon is { Length: > 0 })
        {
            var bitmap = new BitmapImage();
            using var stream = new MemoryStream(match.Icon).AsRandomAccessStream();
            bitmap.SetSource(stream);
            row.Children.Add(new Image { Source = bitmap, Width = 32, Height = 32 });
        }
        else
        {
            row.Children.Add(new SymbolIcon(Symbol.AllApps) { Width = 32 });
        }
        var labels = new StackPanel { Spacing = 3 };
        labels.Children.Add(new TextBlock
        {
            Text = string.IsNullOrEmpty(match.Name) ? match.Process : match.Name,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (details.Length > 0)
        {
            labels.Children.Add(new TextBlock
            {
                Text = details, FontSize = 12, Opacity = 0.75,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        Grid.SetColumn(labels, 1);
        row.Children.Add(labels);
        return row;
    }

    public static async Task<WindowTarget?> PickAsync(FrameworkElement owner)
    {
        var list = new ListView { MaxHeight = 360, MinHeight = 100 };
        var refresh = new Button { Content = "刷新" };
        var content = new StackPanel { Spacing = 8, Children = { refresh, list } };
        var dialog = new ContentDialog
        {
            Title = "选择窗口", Content = content, XamlRoot = owner.XamlRoot, RequestedTheme = owner.ActualTheme,
            PrimaryButtonText = "取消", SecondaryButtonText = "选择",
            DefaultButton = ContentDialogButton.Secondary, IsSecondaryButtonEnabled = false
        };
        WindowTarget? selected = null;
        async Task Refresh()
        {
            refresh.IsEnabled = false;
            list.Items.Clear();
            foreach (var target in await Task.Run(WindowCatalog.ListAsync))
            {
                var item = new ListViewItem
                {
                    Content = Identity(target.Match, $"{(string.IsNullOrWhiteSpace(target.Title) ? "无标题" : target.Title)}\n{target.Match.Process}"),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch, Tag = target
                };
                item.DoubleTapped += (_, _) =>
                {
                    selected = target;
                    dialog.Hide();
                };
                list.Items.Add(item);
            }
            refresh.IsEnabled = true;
        }
        list.SelectionChanged += (_, _) => dialog.IsSecondaryButtonEnabled = list.SelectedItem != null;
        dialog.SecondaryButtonClick += (_, _) => selected = (WindowTarget)((ListViewItem)list.SelectedItem).Tag;
        refresh.Click += async (_, _) => await Refresh();
        dialog.Opened += async (_, _) => await Refresh();
        await dialog.ShowAsync();
        return selected;
    }
}
