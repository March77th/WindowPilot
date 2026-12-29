using CommunityToolkit.WinUI.Behaviors;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Xaml.Interactivity;

namespace WindowPilot.Views;

public sealed class NoticeBar : InfoBar
{
    private readonly StackedNotificationsBehavior _messages = new();

    public NoticeBar() => Interaction.GetBehaviors(this).Add(_messages);

    internal void Show(string message, InfoBarSeverity severity = InfoBarSeverity.Success)
    {
        // 新结果替换旧提示，重复操作重新计时。
        _messages.Clear();
        _messages.Show(new Notification
        {
            Message = message,
            Severity = severity,
            Duration = severity switch
            {
                InfoBarSeverity.Success => TimeSpan.FromSeconds(2),
                InfoBarSeverity.Informational => TimeSpan.FromSeconds(3),
                InfoBarSeverity.Warning => TimeSpan.FromSeconds(4),
                _ => null
            }
        });
    }
}
