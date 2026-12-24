using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WindowPilot.Views;

internal sealed class SizeFields : Grid
{
    public TextBox WidthBox { get; } = new() { Header = "宽度（像素）" };
    public TextBox HeightBox { get; } = new() { Header = "高度（像素）" };

    public SizeFields(int width, int height)
    {
        ColumnSpacing = 12;
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition());
        WidthBox.Text = width.ToString();
        HeightBox.Text = height.ToString();
        SetColumn(HeightBox, 1);
        Children.Add(WidthBox);
        Children.Add(HeightBox);
    }

    public static int Read(TextBox box) =>
        int.TryParse(box.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : 0;

    public int PixelWidth => Read(WidthBox);
    public int PixelHeight => Read(HeightBox);
    public bool Valid => PixelWidth > 0 && PixelHeight > 0;
}
