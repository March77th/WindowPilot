using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace WindowPilot.Views;

public sealed partial class AboutPage : Page
{
    // 同一项目的子包共用一个主页入口。
    private static readonly (string Name, string Url)[] Components =
    [
        (".NET", "https://github.com/dotnet/runtime"),
        ("CommunityToolkit.Mvvm", "https://github.com/CommunityToolkit/dotnet"),
        ("CommunityToolkit.WinUI", "https://github.com/CommunityToolkit/Windows"),
        ("H.NotifyIcon", "https://github.com/HavenDV/H.NotifyIcon"),
        ("Inno Setup", "https://jrsoftware.org/isinfo.php"),
        ("Meziantou.Framework", "https://github.com/meziantou/Meziantou.Framework"),
        ("Microsoft WebView2", "https://developer.microsoft.com/microsoft-edge/webview2/"),
        ("Microsoft.Xaml.Behaviors", "https://github.com/microsoft/XamlBehaviors"),
        ("System.Drawing.Common", "https://github.com/dotnet/winforms"),
        ("TaskScheduler", "https://github.com/dahall/TaskScheduler"),
        ("WebDav.Client", "https://github.com/skazantsev/WebDavClient"),
        ("Windows App SDK", "https://github.com/microsoft/WindowsAppSDK"),
        ("Windows SDK for .NET", "https://www.nuget.org/packages/Microsoft.Windows.SDK.NET.Ref")
    ];

    public AboutPage()
    {
        InitializeComponent();
        VersionLabel.Text = $"版本 {typeof(App).Assembly.GetName().Version!.ToString(3)}";
    }

    private async void OpenProject(object sender, RoutedEventArgs args) =>
        await Launcher.LaunchUriAsync(new Uri("https://github.com/March77th/WindowPilot"));

    private async void ShowLicense(object sender, RoutedEventArgs args)
    {
        using var reader = new StreamReader(typeof(App).Assembly.GetManifestResourceStream("LICENSE")!);
        var body = new TextBox
        {
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
            Width = Math.Min(668, XamlRoot.Size.Width - 104),
            Height = Math.Clamp(XamlRoot.Size.Height - 240, 120, 440),
            FontFamily = new FontFamily("Consolas"), Text = reader.ReadToEnd()
        };
        await ShowDialogAsync((SettingsCard)sender, body);
    }

    private async void ShowComponents(object sender, RoutedEventArgs args)
    {
        var links = new StackPanel();
        foreach (var (name, url) in Components)
        {
            var row = new Grid();
            row.Children.Add(new TextBlock { Text = name });
            row.Children.Add(new FontIcon { Glyph = "\uE8A7", FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right });
            links.Children.Add(new HyperlinkButton
            {
                Content = row, NavigateUri = new Uri(url),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            });
        }
        await ShowDialogAsync((SettingsCard)sender, new ScrollViewer
        {
            Content = links, Width = Math.Min(380, XamlRoot.Size.Width - 104),
            MaxHeight = Math.Max(120, XamlRoot.Size.Height - 220)
        });
    }

    private async Task ShowDialogAsync(SettingsCard card, FrameworkElement content)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = card.Header,
            Content = content, CloseButtonText = "关闭"
        };
        dialog.Resources["ContentDialogMaxWidth"] = 720d;
        await dialog.ShowAsync();
    }
}
