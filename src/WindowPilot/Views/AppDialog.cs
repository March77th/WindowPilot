using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WindowPilot.Views;

internal static class AppDialog
{
    // WinUI 按 Primary、Secondary 从左到右排列，右侧操作作为默认按钮。
    public static ContentDialog Create(FrameworkElement owner, object title, object content, string confirm) => new()
    {
        XamlRoot = owner.XamlRoot, RequestedTheme = owner.ActualTheme,
        Title = title, Content = content,
        PrimaryButtonText = "取消", SecondaryButtonText = confirm,
        DefaultButton = ContentDialogButton.Secondary
    };
}
