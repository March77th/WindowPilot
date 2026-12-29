using Microsoft.UI.Xaml.Controls;
using WindowPilot.Services;

namespace WindowPilot.Views;

public sealed partial class GeneralPage : Page
{
    internal GeneralPage(Preferences settings, Action refresh)
    {
        InitializeComponent();
        Startup.Loaded += StateSwitch.AlignLeft;
        settings.RefreshLogin();
        Startup.IsOn = settings.AutoStart;
        Startup.Toggled += (_, _) =>
        {
            // 失败回填开关时不再次操作登录任务。
            if (Startup.IsOn != settings.AutoStart)
            {
                string? error = settings.ChangeLogin(Startup.IsOn);
                Startup.IsOn = settings.AutoStart;
                if (error != null) Status.Show(error, InfoBarSeverity.Error);
                else Status.IsOpen = false;
                refresh();
            }
        };
    }
}
