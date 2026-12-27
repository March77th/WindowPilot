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

    internal BackupPage(WindowId window, Preferences settings, Hotkeys hotkeys, Action refresh)
    {
        InitializeComponent();
        _window = window;
        _settings = settings;
        _hotkeys = hotkeys;
        _refresh = refresh;
        ShowConnection();
    }

    private void ShowConnection()
    {
        var endpoint = _settings.Connection;
        bool available = endpoint != null && CredentialStore.Read(endpoint) != null;
        Transfers.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        ConnectionState.Text = available
            ? $"{endpoint!.Address}\n上次同步　{endpoint.LastSync?.ToLocalTime().ToString("g") ?? "尚未同步"}"
            : endpoint == null ? "尚未连接" : "没有匹配的凭据，请重新测试连接。";
    }

    private ContentDialog Dialog(string title, object content, string primary) => new()
    {
        XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = title, Content = content,
        PrimaryButtonText = primary, CloseButtonText = "取消"
    };

    private static bool Expected(Exception ex) => ex is IOException or UnauthorizedAccessException or
        COMException or FormatException or HttpRequestException or TaskCanceledException or Win32Exception or
        InvalidOperationException or ArgumentException or JsonException;

    private async Task RunAsync(Func<Task> operation)
    {
        if (_settings.PendingOperations == 0)
        {
            _settings.PendingOperations++;
            Status.IsOpen = false;
            try
            {
                await operation();
            }
            catch (Exception ex) when (Expected(ex))
            {
                Report(ex is JsonException ? "备份格式或版本无效，未应用设置。" : ex.Message, InfoBarSeverity.Error);
            }
            finally
            {
                _settings.PendingOperations--;
                ShowConnection();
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
        test.Click += async (_, _) =>
        {
            dialog.IsPrimaryButtonEnabled = false;
            test.IsEnabled = address.IsEnabled = user.IsEnabled = password.IsEnabled = false;
            result.Text = "正在用临时文件验证读写、移动、覆盖和删除权限…";
            try
            {
                var dav = new WebDav(new(address.Text.Trim(), user.Text), password.Password);
                await dav.TestAsync();
                result.Text = "新建、覆盖和清理验证通过，将使用 WindowPilot/settings.json。";
                dialog.IsPrimaryButtonEnabled = true;
            }
            catch (Exception ex) when (Expected(ex))
            {
                result.Text = ex.Message;
            }
            finally
            {
                test.IsEnabled = address.IsEnabled = user.IsEnabled = password.IsEnabled = true;
            }
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            var endpoint = new DavConnection(address.Text.Trim(), user.Text);
            _settings.Connection = endpoint;
            if (_settings.Save())
            {
                try
                {
                    CredentialStore.Write(endpoint, password.Password);
                    Report("连接已保存。");
                }
                catch (Win32Exception)
                {
                    _settings.Connection = previous;
                    _settings.Save();
                    throw;
                }
            }
            else
            {
                _settings.Connection = previous;
                throw new IOException(_settings.Error);
            }
        }
    });

    private WebDav Connect()
    {
        var endpoint = _settings.Connection!;
        return new WebDav(endpoint, CredentialStore.Read(endpoint) ?? throw new InvalidOperationException("请重新验证连接。"));
    }

    private void Synced()
    {
        _settings.Connection = _settings.Connection! with { LastSync = DateTimeOffset.Now };
        if (!_settings.Save()) Report(_settings.Error!, InfoBarSeverity.Warning);
    }

    private async void Upload(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        var dav = Connect();
        bool exists = await dav.ExistsAsync();
        if (!exists || await Dialog("覆盖云端备份？", "云端仅保留一份设置，原文件将被替换。", "覆盖").ShowAsync() == ContentDialogResult.Primary)
        {
            await dav.TransferAsync(_settings.Export().ToJsonString(), exists);
            Report("已上传设置。");
            Synced();
        }
    });

    private async void Download(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        if (await Restore(await Connect().DownloadAsync())) Synced();
    });

    private async void Disconnect(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        if (await Dialog("断开 WebDAV？", "移除本机连接和保存的凭据，保留云端备份。", "断开").ShowAsync() == ContentDialogResult.Primary)
        {
            CredentialStore.Delete();
            _settings.Connection = null;
            if (!_settings.Save()) throw new IOException(_settings.Error);
            Report("已断开连接。");
        }
    });
}
