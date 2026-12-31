using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowPilot.Services;
using WindowPilot.ViewModels;

namespace WindowPilot.Views;

public sealed partial class PanelPage : Page
{
    private PanelViewModel Model { get; }

    internal PanelPage(Preferences settings, Action updateWarning)
    {
        InitializeComponent();
        Center.Loaded += StateSwitch.AlignLeft;
        Model = new(settings, updateWarning, EditAsync);
        Center.IsOn = settings.CenterAfterResize;
        Center.Toggled += (_, _) =>
        {
            Center.IsOn = settings.Change(settings.CenterAfterResize, Center.IsOn, value => settings.CenterAfterResize = value);
            updateWarning();
        };
    }

    private void ConfirmDelete(object sender, RoutedEventArgs args)
    {
        var button = (Button)sender;
        ConfirmFlyout.Show(button, "确定要删除此尺寸吗？", "删除", Model.DeleteCommand, button.DataContext);
    }

    private void Reordered(ListViewBase sender, DragItemsCompletedEventArgs args) => Model.SavePresets();

    private async Task<Preset?> EditAsync(Preset? original)
    {
        var fields = new SizeFields(original?.Width ?? 1800, original?.Height ?? 1200);
        var ratios = new (int X, int Y)[] { (1, 1), (4, 3), (3, 2), (16, 9) };
        var ratio = new Segmented
        {
            ItemsSource = ratios.Select(r => $"{r.X}:{r.Y}").ToArray(), SelectedIndex = 2, IsEnabled = false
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
        ratio.OnChoiceChanged(() => Adjust(true));
        locked.Click += (_, _) =>
        {
            ratio.IsEnabled = locked.IsChecked == true;
            Adjust(true);
        };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(fields);
        content.Children.Add(new StackPanel { Spacing = 8, Children = { locked, ratio } });
        content.Children.Add(error);
        var dialog = AppDialog.Create(this, original == null ? "添加常用尺寸" : "编辑常用尺寸", content, "保存");
        AppDialog.ConfigureEditor(dialog, 400, 400);
        dialog.SecondaryButtonClick += (_, e) =>
        {
            var value = new Preset(fields.PixelWidth, fields.PixelHeight);
            if (!fields.Valid || (original != value && Model.Presets.Contains(value)))
            {
                error.Text = fields.Valid ? "该尺寸已存在。" : "宽度和高度必须是正整数。";
                e.Cancel = true;
            }
        };
        return await dialog.ShowAsync() == ContentDialogResult.Secondary
            ? new Preset(fields.PixelWidth, fields.PixelHeight) : null;
    }
}
