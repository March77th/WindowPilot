using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WindowPilot.Views;

internal static class StateSwitch
{
    // 交换系统模板的状态文字列和滑块列，保留滑动方向及整行点击区域。
    public static void AlignLeft(object sender, RoutedEventArgs args)
    {
        var toggle = (ToggleSwitch)sender;
        toggle.Loaded -= AlignLeft;
        toggle.MinWidth = 0;
        toggle.HorizontalAlignment = HorizontalAlignment.Right;
        // 动态添加的规则开关在 Loaded 时可能尚未生成模板子元素。
        toggle.ApplyTemplate();
        var root = (Grid)VisualTreeHelper.GetChild(toggle, 0);
        var track = root.Children.OfType<Grid>().First(g => g.ColumnDefinitions.Count == 3);
        foreach (FrameworkElement child in track.Children)
        {
            if (Grid.GetColumnSpan(child) == 1)
            {
                Grid.SetColumn(child, child is ContentPresenter ? 0 : 2);
            }
        }
    }
}
