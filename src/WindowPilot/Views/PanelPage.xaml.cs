using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowPilot.Services;

namespace WindowPilot.Views;

public sealed partial class PanelPage : Page
{
    private readonly ObservableCollection<Preset> _presets;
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
        _presets = new(settings.Presets);
        Sizes.ItemsSource = _presets;
    }

    private void SavePresets()
    {
        // 拖动先改变界面顺序，保存失败时再从配置恢复。
        if (!_settings.EditList(_settings.Presets, items =>
        {
            items.Clear();
            items.AddRange(_presets);
        }))
        {
            _presets.Clear();
            foreach (var item in _settings.Presets) _presets.Add(item);
        }
        _updateWarning();
    }

    private void Reordered(ListViewBase sender, DragItemsCompletedEventArgs args) => SavePresets();

    private async void EditPreset(object sender, RoutedEventArgs args) =>
        await EditAsync((Preset)((Button)sender).DataContext);

    // 覆盖导入允许同尺寸的独立条目。
    private int IndexOf(Preset preset) => _settings.Presets.FindIndex(item => ReferenceEquals(item, preset));

    private void DeletePreset(object sender, RoutedEventArgs args)
    {
        _presets.RemoveAt(IndexOf((Preset)((Button)sender).DataContext));
        SavePresets();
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
        var dialog = AppDialog.Create(this, original == null ? "添加常用尺寸" : "编辑常用尺寸", content, "保存");
        AppDialog.ConfigureEditor(dialog, 360, 400);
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
            if (original == null) _presets.Add(value);
            else _presets[IndexOf(original)] = value;
            SavePresets();
        }
    }
}
