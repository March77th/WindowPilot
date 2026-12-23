using Microsoft.UI.Xaml.Controls;

namespace WindowPilot.Views;

public sealed partial class AboutPage : Page
{
    public AboutPage()
    {
        InitializeComponent();
        VersionLabel.Text = $"版本 {typeof(App).Assembly.GetName().Version!.ToString(3)}";
    }
}
