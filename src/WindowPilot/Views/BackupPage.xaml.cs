using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using WindowPilot.Interop;
using WindowPilot.Services;

namespace WindowPilot.Views;

public sealed partial class BackupPage : Page
{
    private readonly Preferences _settings;
    private readonly Hotkeys _hotkeys;
    private readonly WindowId _window;
    private readonly Action _refresh;
    private readonly Action<bool> _setNavigationBusy;
    private CancellationTokenSource? _transfer;
    private CancellationTokenSource? _timeQuery;

    internal BackupPage(WindowId window, Preferences settings, Hotkeys hotkeys, Action refresh, Action<bool> setBusy)
    {
        InitializeComponent();
        _window = window;
        _settings = settings;
        _hotkeys = hotkeys;
        _refresh = refresh;
        _setNavigationBusy = setBusy;
        Loaded += (_, _) => ShowConnection();
        Unloaded += (_, _) => _timeQuery?.Cancel();
    }

    private async void ShowConnection()
    {
        _timeQuery?.Cancel();
        var endpoint = _settings.Connection;
        if (endpoint != null && CredentialStore.Read(endpoint) is string password)
        {
            Transfers.Visibility = Visibility.Visible;
            string summary = $"{endpoint.Address}\n上次同步　{endpoint.LastSync?.ToLocalTime().ToString("g") ?? "尚未同步"}\n云端备份时间　";
            ConnectionState.Text = summary + "正在查询…";
            using var query = new CancellationTokenSource();
            _timeQuery = query;
            string time;
            try
            {
                var info = await new WebDav(endpoint, password, query.Token).GetBackupInfoAsync();
                time = info == null ? "暂无备份" : info.LastModified?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "服务器未提供";
            }
            catch (Exception ex) when (Expected(ex))
            {
                time = "暂时无法获取";
            }
            // 页面切换或连接变化后，旧结果不再更新界面。
            if (_timeQuery == query)
            {
                _timeQuery = null;
                if (!query.IsCancellationRequested) ConnectionState.Text = summary + time;
            }
        }
        else
        {
            Transfers.Visibility = Visibility.Collapsed;
            ConnectionState.Text = endpoint == null ? "尚未连接" : "没有匹配的凭据，请重新测试连接。";
        }
    }

    private ContentDialog Dialog(string title, object content, string primary) => new()
    {
        XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = title, Content = content,
        PrimaryButtonText = primary, CloseButtonText = "取消"
    };

    private static bool Expected(Exception ex) => ex is IOException or UnauthorizedAccessException or
        COMException or FormatException or HttpRequestException or OperationCanceledException or System.Xml.XmlException or Win32Exception or
        InvalidOperationException or ArgumentException or JsonException;

    private static string Describe(Exception ex) => ex switch
    {
        JsonException => "备份格式或版本无效，未应用设置。",
        System.Xml.XmlException => "服务器返回的 WebDAV 文件信息无效。",
        OperationCanceledException => "请求超时，请检查网络后重试。",
        HttpRequestException http => (int?)http.StatusCode switch
        {
            401 => "登录失败，请检查用户名和应用密码。",
            403 => "服务器拒绝访问，请检查目录权限。",
            404 => "找不到云端备份或目录，请检查连接设置。",
            405 or 501 => "服务器不支持所需的 WebDAV 操作。",
            429 => "请求过于频繁，请稍后重试。",
            507 => "云端剩余空间不足。",
            null => "无法连接服务器，请检查地址和网络。",
            var code => $"WebDAV 请求失败（HTTP {code}）。"
        },
        _ => ex.Message
    };

    private void SetBusy(bool busy)
    {
        _setNavigationBusy(busy);
        ImportButton.IsEnabled = ExportButton.IsEnabled = ConfigureButton.IsEnabled = !busy;
        foreach (Button button in Transfers.Children) button.IsEnabled = !busy;
    }

    private async Task RunAsync(Func<Task> operation)
    {
        if (_settings.PendingOperations == 0)
        {
            _settings.PendingOperations++;
            SetBusy(true);
            Status.IsOpen = false;
            try
            {
                await operation();
            }
            catch (Exception ex) when (Expected(ex))
            {
                Report(Describe(ex), InfoBarSeverity.Error);
            }
            finally
            {
                _settings.PendingOperations--;
                SetBusy(false);
            }
        }
    }

    private void Report(string text, InfoBarSeverity severity = InfoBarSeverity.Success)
    {
        Status.Message = text;
        Status.Severity = severity;
        Status.IsOpen = true;
    }

    private async void Export(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        var picker = new FileSavePicker(_window) { SuggestedFileName = "settings" };
        picker.FileTypeChoices.Add("JSON 文件", new List<string> { ".json" });
        var file = await picker.PickSaveFileAsync();
        if (file != null)
        {
            await _settings.ExportFileAsync(file.Path);
            Report("已导出设置。");
        }
    });

    private async void Import(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        var picker = new FileOpenPicker(_window);
        picker.FileTypeFilter.Add(".json");
        var file = await picker.PickSingleFileAsync();
        if (file != null) await Restore(await File.ReadAllTextAsync(file.Path));
    });

    private async Task<bool> Restore(string json)
    {
        var next = _settings.Preview(json);
        var mode = new ComboBox
        {
            ItemsSource = new[] { "兼容（保留本地重复项）", "覆盖（替换备份中的类别）" },
            SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var machine = new CheckBox { Content = "同时导入机器专属设置" };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(mode);
        content.Children.Add(new TextBlock
        {
            Text = "单值偏好按备份恢复。兼容模式合并名单、规则和常用尺寸。未包含的类别保持不变。",
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(machine);
        content.Children.Add(new TextBlock
        {
            Text = $"开机自启：{(next.AutoStart ? "开" : "关")}\n目标显示器：" +
                (next.Display switch { "original" => "窗口所在显示器", "primary" => "主显示器", "cursor" => "鼠标所在显示器", _ => next.Display }),
            TextWrapping = TextWrapping.Wrap
        });
        bool accepted = await Dialog("恢复设置", content, "确认恢复").ShowAsync() == ContentDialogResult.Primary;
        if (accepted)
        {
            await _settings.RestoreAsync(next, mode.SelectedIndex == 1, machine.IsChecked == true, _hotkeys);
            _refresh();
            if (_hotkeys.Warning is string warning) Report($"设置已恢复。{warning}", InfoBarSeverity.Warning);
            else Report("设置已恢复。");
        }
        return accepted;
    }

    private void SaveConnection(DavConnection? endpoint, string? password = null)
    {
        // 先写配置，避免保存失败时丢失原凭据。
        var previous = _settings.Connection;
        _settings.Connection = endpoint;
        if (!_settings.Save())
        {
            _settings.Connection = previous;
            throw new IOException(_settings.Error);
        }
        try
        {
            if (endpoint == null) CredentialStore.Delete();
            else CredentialStore.Write(endpoint, password!);
        }
        catch (Win32Exception)
        {
            _settings.Connection = previous;
            if (!_settings.Save()) throw new IOException("凭据更新失败，原连接设置未能恢复。");
            throw;
        }
        ShowConnection();
    }

    private async void Configure(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        var previous = _settings.Connection;
        var address = new TextBox { Header = "WebDAV 地址", PlaceholderText = "https://example.com/dav/", Text = previous?.Address ?? "" };
        var user = new TextBox { Header = "用户名", Text = previous?.User ?? "" };
        var password = new PasswordBox { Header = "密码" };
        var test = new Button { Content = "测试连接" };
        var result = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 420 };
        var content = new StackPanel { Spacing = 10, Children = { address, user, password, test, result } };
        var dialog = Dialog("WebDAV 连接", content, "保存");
        dialog.IsPrimaryButtonEnabled = false;
        void Invalidate()
        {
            dialog.IsPrimaryButtonEnabled = false;
            result.Text = address.Text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                ? "HTTP 不加密连接，建议使用 HTTPS。" : "";
        }
        address.TextChanged += (_, _) => Invalidate();
        user.TextChanged += (_, _) => Invalidate();
        password.PasswordChanged += (_, _) => Invalidate();
        CancellationTokenSource? testing = null;
        dialog.Closing += (_, closing) =>
        {
            if (testing != null)
            {
                closing.Cancel = true;
                testing.Cancel();
                result.Text = "正在取消并清理测试文件…";
            }
        };
        test.Click += async (_, _) =>
        {
            dialog.IsPrimaryButtonEnabled = false;
            test.IsEnabled = address.IsEnabled = user.IsEnabled = password.IsEnabled = false;
            using var cancellation = new CancellationTokenSource();
            testing = cancellation;
            result.Text = "正在验证备份的创建、覆盖、读回和清理…";
            try
            {
                var dav = new WebDav(new(address.Text.Trim(), user.Text), password.Password, cancellation.Token);
                await dav.TestAsync();
                cancellation.Token.ThrowIfCancellationRequested();
                result.Text = "新建、覆盖和清理验证通过，将使用 WindowPilot/settings.json。";
                dialog.IsPrimaryButtonEnabled = true;
            }
            catch (Exception ex) when (Expected(ex))
            {
                result.Text = ex is OperationCanceledException && cancellation.IsCancellationRequested ? "已取消测试。" : Describe(ex);
            }
            finally
            {
                testing = null;
                test.IsEnabled = address.IsEnabled = user.IsEnabled = password.IsEnabled = true;
            }
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            SaveConnection(new DavConnection(address.Text.Trim(), user.Text), password.Password);
            Report("连接已保存。");
        }
    });

    private void Cancel(object sender, RoutedEventArgs args)
    {
        CancelTransfer.IsEnabled = false;
        Stage.Text = "正在取消并核对结果…";
        _transfer?.Cancel();
    }

    private Task Transfer(string stage, Func<WebDav, Task> operation) => RunAsync(async () =>
    {
        using var cancellation = new CancellationTokenSource();
        _transfer = cancellation;
        Stage.Text = stage;
        Progress.Visibility = Visibility.Visible;
        CancelTransfer.IsEnabled = true;
        try
        {
            var endpoint = _settings.Connection!;
            var password = CredentialStore.Read(endpoint) ?? throw new InvalidOperationException("请重新验证连接。");
            await operation(new WebDav(endpoint, password, cancellation.Token));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Report("已取消操作。", InfoBarSeverity.Informational);
        }
        finally
        {
            _transfer = null;
            Progress.Visibility = Visibility.Collapsed;
            ShowConnection();
        }
    });

    private void Synced()
    {
        _settings.Connection = _settings.Connection! with { LastSync = DateTimeOffset.Now };
        if (!_settings.Save()) Report(_settings.Error!, InfoBarSeverity.Warning);
    }

    private async void Upload(object sender, RoutedEventArgs args) => await Transfer("正在检查云端备份…", async dav =>
    {
        var current = await dav.InspectAsync();
        if (current == null || await Dialog("覆盖云端备份？", "云端仅保留一份设置，原文件将被替换。", "覆盖").ShowAsync() == ContentDialogResult.Primary)
        {
            Stage.Text = "正在上传并校验备份…";
            await dav.TransferAsync(_settings.Export().ToJsonString(), current);
            Report("已上传设置。");
            Synced();
        }
    });

    private async void Download(object sender, RoutedEventArgs args) => await Transfer("正在下载备份…", async dav =>
    {
        if (await Restore(await dav.DownloadAsync())) Synced();
    });

    private async void Disconnect(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        if (await Dialog("断开 WebDAV？", "移除本机连接和保存的凭据，保留云端备份。", "断开").ShowAsync() == ContentDialogResult.Primary)
        {
            SaveConnection(null);
            Report("已断开连接。");
        }
    });
}
