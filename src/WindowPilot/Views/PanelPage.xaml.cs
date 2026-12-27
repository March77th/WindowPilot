using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowPilot.Services;

namespace WindowPilot.Views;

public sealed partial class PanelPage : Page
{
    private readonly Preferences _settings;
    private readonly Action _updateWarning;

    internal PanelPage(Preferences settings, Action updateWarning)
    {
        InitializeComponent();
        _settings = settings;
        _updateWarning = updateWarning;
        Center.Loaded += StateSwitch.AlignLeft;
        Center.IsOn = settings.CenterAfterResize;
        Center.Toggled += (_, _) =>
        {
            Center.IsOn = settings.Change(settings.CenterAfterResize, Center.IsOn, value => settings.CenterAfterResize = value);
            updateWarning();
        };
        Render();
    }

    private void Render()
    {
        Sizes.Items.Clear();
        foreach (var preset in _settings.Presets)
        {
            var row = new Grid { ColumnSpacing = 12, Tag = preset, Padding = new Thickness(0, 8, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var label = new TextBlock { Text = preset.ToString(), VerticalAlignment = VerticalAlignment.Center };
            var edit = new Button { Content = "编辑" };
            var delete = new Button { Content = "删除" };
            edit.Click += async (_, _) => await EditAsync(preset);
            delete.Click += (_, _) => Edit(items => items.RemoveAll(item => ReferenceEquals(item, preset)));
            Grid.SetColumn(label, 1);
            Grid.SetColumn(edit, 2);
            Grid.SetColumn(delete, 3);
            row.Children.Add(new FontIcon { Glyph = "\uE700", FontSize = 14, Opacity = 0.65 });
            row.Children.Add(label);
            row.Children.Add(edit);
            row.Children.Add(delete);
            Sizes.Items.Add(row);
        }
    }

    private void Reordered(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        var order = Sizes.Items.Cast<Grid>().Select(row => (Preset)row.Tag).ToList();
        bool saved = _settings.EditList(_settings.Presets, items =>
        {
            items.Clear();
            items.AddRange(order);
        });
        _updateWarning();
        if (!saved) Render();
    }

    private void Edit(Action<List<Preset>> edit)
    {
        _settings.EditList(_settings.Presets, edit);
        _updateWarning();
        Render();
    }

    private async void Add(object sender, RoutedEventArgs args) => await EditAsync(null);

    private async Task EditAsync(Preset? original)
    {
        var fields = new SizeFields(original?.Width ?? 1800, original?.Height ?? 1200);
        var ratios = new (int X, int Y)[] { (1, 1), (4, 3), (3, 2), (16, 9) };
        var ratio = new ComboBox
        {
            ItemsSource = ratios.Select(r => $"{r.X}:{r.Y}").ToArray(), SelectedIndex = 0, IsEnabled = false
        };
        var locked = new CheckBox { Content = "锁定比例" };
        bool updating = false;
        void Adjust(bool fromWidth)
        {
            if (!updating && locked.IsChecked == true)
            {
                var (x, y) = ratios[ratio.SelectedIndex];
                var input = fromWidth ? fields.PixelWidth : fields.PixelHeight;
                var value = Math.Round(fromWidth ? (decimal)input * y / x : (decimal)input * x / y, MidpointRounding.AwayFromZero);
                var other = fromWidth ? fields.HeightBox : fields.WidthBox;
                updating = true;
                other.Text = value is > 0 and <= int.MaxValue ? value.ToString() : "";
                updating = false;
            }
        }
        fields.WidthBox.TextChanging += (_, _) => Adjust(true);
        fields.HeightBox.TextChanging += (_, _) => Adjust(false);
        ratio.SelectionChanged += (_, _) => Adjust(true);
        locked.Click += (_, _) =>
        {
            ratio.IsEnabled = locked.IsChecked == true;
            Adjust(true);
        };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(fields);
        content.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { locked, ratio } });
        content.Children.Add(error);
        var dialog = new ContentDialog
        {
            Title = original == null ? "添加常用尺寸" : "编辑常用尺寸", XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
            Content = content, PrimaryButtonText = "取消", SecondaryButtonText = "保存",
            DefaultButton = ContentDialogButton.Secondary
        };
        dialog.SecondaryButtonClick += (_, e) =>
        {
            var value = new Preset(fields.PixelWidth, fields.PixelHeight);
            if (!fields.Valid || (original != value && _settings.Presets.Contains(value)))
            {
                error.Text = fields.Valid ? "该尺寸已存在。" : "宽度和高度必须是正整数。";
                e.Cancel = true;
            }
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Secondary)
        {
            var value = new Preset(fields.PixelWidth, fields.PixelHeight);
            Edit(items =>
            {
                if (original == null) items.Add(value);
                else items[items.FindIndex(item => ReferenceEquals(item, original))] = value;
            });
        }
    }
}
