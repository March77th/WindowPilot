using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WindowPilot.Views;

internal sealed class SizeFields : Grid
{
    public TextBox WidthBox { get; } = new() { Header = "宽度（像素）" };
    public TextBox HeightBox { get; } = new() { Header = "高度（像素）" };

    public SizeFields(int width, int height, Func<TextBox, FrameworkElement>? wrap = null)
    {
        ColumnSpacing = 12;
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition());
        WidthBox.Text = width.ToString();
        HeightBox.Text = height.ToString();
        var widthField = wrap?.Invoke(WidthBox) ?? WidthBox;
        var heightField = wrap?.Invoke(HeightBox) ?? HeightBox;
        SetColumn(heightField, 1);
        Children.Add(widthField);
        Children.Add(heightField);
    }

    public static int Read(TextBox box) =>
        int.TryParse(box.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : 0;

    public int PixelWidth => Read(WidthBox);
    public int PixelHeight => Read(HeightBox);
    public bool Valid => PixelWidth > 0 && PixelHeight > 0;
}
