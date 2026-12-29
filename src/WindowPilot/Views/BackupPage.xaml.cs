using CommunityToolkit.WinUI;
using CommunityToolkit.WinUI.Controls;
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
            Cloud.Description = summary + "正在查询…";
            using var query = _timeQuery = new CancellationTokenSource();
            string time;
            try
            {
                var info = await new DavBackup(endpoint, password, query.Token).GetBackupInfoAsync();
                time = info == null ? "暂无备份" : info.LastModifiedDate?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "服务器未提供";
            }
            catch (Exception ex) when (Expected(ex))
            {
                time = "暂时无法获取";
            }
            // 页面切换或连接变化后，旧结果不再更新界面。
            if (_timeQuery == query) _timeQuery = null;
            if (!query.IsCancellationRequested) Cloud.Description = summary + time;
        }
        else
        {
            Transfers.Visibility = Visibility.Collapsed;
            Cloud.Description = endpoint == null ? "尚未连接" : "没有匹配的凭据，请重新测试连接。";
        }
    }

    private static bool Expected(Exception ex) => ex is IOException or UnauthorizedAccessException or
        COMException or FormatException or HttpRequestException or OperationCanceledException or System.Xml.XmlException or Win32Exception or
        InvalidOperationException or ArgumentException or JsonException;

    private static string Describe(Exception ex, bool testing = false) => ex switch
    {
        JsonException => "备份格式或版本无效，未应用设置。",
        UriFormatException when testing => "WebDAV 地址无效",
        System.Xml.XmlException when testing => "WebDAV 目录不可用",
        System.Xml.XmlException => "服务器返回的 WebDAV 文件信息无效。",
        OperationCanceledException => testing ? "连接超时" : "请求超时，请检查网络后重试。",
        HttpRequestException http => (int?)http.StatusCode switch
        {
            >= 300 and < 400 => "请填写重定向后的 WebDAV 目录地址。",
            401 => testing ? "用户名或密码错误" : "登录失败，请检查用户名和应用密码。",
            403 => testing ? "没有访问权限" : "服务器拒绝访问，请检查目录权限。",
            404 => testing ? "WebDAV 目录不存在" : "找不到云端备份或目录，请检查连接设置。",
            405 or 501 => "服务器不支持所需的 WebDAV 操作。",
            429 => "请求过于频繁，请稍后重试。",
            507 => "云端剩余空间不足。",
            null => testing ? "无法连接服务器" : "无法连接服务器，请检查地址和网络。",
            var code => $"WebDAV 请求失败（HTTP {code}）。"
        },
        _ => ex.Message
    };

    private void SetBusy(bool busy)
    {
        _settings.BackupBusy = busy;
        _setNavigationBusy(busy);
        ImportButton.IsEnabled = ExportButton.IsEnabled = Cloud.IsEnabled = !busy;
    }

    private async Task RunAsync(Func<Task> operation)
    {
        if (!_settings.BackupBusy)
        {
            SetBusy(true);
            Status.IsOpen = false;
            try
            {
                await operation();
            }
            catch (OperationCanceledException) when (_transfer?.IsCancellationRequested == true)
            {
                Status.Show("已取消操作。", InfoBarSeverity.Informational);
            }
            catch (Exception ex) when (Expected(ex))
            {
                Status.Show(Describe(ex), InfoBarSeverity.Error);
            }
            finally
            {
                SetBusy(false);
                if (_transfer != null)
                {
                    _transfer.Dispose();
                    _transfer = null;
                    Progress.Visibility = Visibility.Collapsed;
                    ShowConnection();
                }
            }
        }
    }

    private async void Export(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        var picker = new FileSavePicker(_window) { SuggestedFileName = "WindowPilot_Backup", DefaultFileExtension = ".json" };
        picker.FileTypeChoices.Add("JSON 文件", new List<string> { ".json" });
        var file = await picker.PickSaveFileAsync();
        if (file != null)
        {
            _settings.RefreshLogin();
            await _settings.ExportFileAsync(file.Path);
            Status.Show("已导出设置。");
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
        _settings.RefreshLogin();
        var next = _settings.Preview(json);
        var mode = new Segmented { ItemsSource = new[] { "兼容", "覆盖" }, SelectedIndex = 0 };
        var description = new TextBlock { TextWrapping = TextWrapping.Wrap };
        void UpdateDescription() => description.Text = (mode.SelectedIndex == 0
            ? "合并名单、规则和常用尺寸，重复项保留本地内容。"
            : "备份中的名单、规则和常用尺寸将替换对应的本地列表。")
            + "单值偏好按备份恢复，未包含的类别保持不变。";
        UpdateDescription();
        mode.OnChoiceChanged(UpdateDescription);
        var machine = new CheckBox { Content = "同时导入机器专属设置" };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(AppDialog.ChoiceRow("导入模式", mode));
        content.Children.Add(description);
        content.Children.Add(machine);
        content.Children.Add(new TextBlock
        {
            Text = $"开机自启（所有管理员账户）：{(next.AutoStart ? "开" : "关")}\n目标显示器：" +
                (next.Display switch { "original" => "窗口所在显示器", "primary" => "主显示器", "cursor" => "鼠标所在显示器", _ => next.Display }),
            TextWrapping = TextWrapping.Wrap
        });
        bool accepted = await AppDialog.Create(this, "恢复设置", content, "确认恢复").ShowAsync() == ContentDialogResult.Secondary;
        if (accepted)
        {
            _settings.Restore(next, mode.SelectedIndex == 1, machine.IsChecked == true, _hotkeys);
            _refresh();
            if (_hotkeys.Warning is string warning) Status.Show($"设置已恢复。{warning}", InfoBarSeverity.Warning);
            else Status.Show("设置已恢复。");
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
        var content = new StackPanel { Spacing = 12, Children = { address, user, password, test, result } };
        var dialog = AppDialog.Create(this, "WebDAV 连接", content, "保存");
        AppDialog.SetFixedSize(dialog, 400, 480);
        dialog.IsSecondaryButtonEnabled = false;
        void Invalidate()
        {
            dialog.IsSecondaryButtonEnabled = false;
            result.Text = address.Text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                ? "HTTP 不加密连接，建议使用 HTTPS。" : "";
        }
        address.TextChanged += (_, _) => Invalidate();
        user.TextChanged += (_, _) => Invalidate();
        password.PasswordChanged += (_, _) => Invalidate();
        using var testing = new CancellationTokenSource();
        dialog.Closing += (_, _) => testing.Cancel();
        test.Click += async (_, _) =>
        {
            dialog.IsSecondaryButtonEnabled = false;
            test.IsEnabled = address.IsEnabled = user.IsEnabled = password.IsEnabled = false;
            var token = testing.Token;
            result.Text = "正在测试连接…";
            try
            {
                var dav = new DavBackup(new(address.Text.Trim(), user.Text), password.Password, token);
                await dav.TestAsync();
                token.ThrowIfCancellationRequested();
                result.Text = "连接成功";
                dialog.IsSecondaryButtonEnabled = true;
                // ContentDialog 的保存按钮位于控件模板中。
                (dialog.FindDescendant("SecondaryButton") as Button)?.Focus(FocusState.Programmatic);
            }
            catch (Exception ex) when (Expected(ex))
            {
                if (!token.IsCancellationRequested) result.Text = Describe(ex, testing: true);
            }
            finally
            {
                test.IsEnabled = address.IsEnabled = user.IsEnabled = password.IsEnabled = true;
            }
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Secondary)
        {
            SaveConnection(new DavConnection(address.Text.Trim(), user.Text), password.Password);
            Status.Show("连接已保存。");
        }
    });

    private void Cancel(object sender, RoutedEventArgs args)
    {
        CancelTransfer.IsEnabled = false;
        Stage.Text = "正在取消…";
        _transfer?.Cancel();
    }

    private Task Transfer(string stage, Func<DavBackup, Task> operation) => RunAsync(() =>
    {
        _timeQuery?.Cancel();
        _transfer = new CancellationTokenSource();
        Stage.Text = stage;
        Progress.Visibility = Visibility.Visible;
        CancelTransfer.IsEnabled = true;
        var endpoint = _settings.Connection!;
        var password = CredentialStore.Read(endpoint) ?? throw new InvalidOperationException("请重新验证连接。");
        return operation(new DavBackup(endpoint, password, _transfer.Token));
    });

    private void Synced()
    {
        var previous = _settings.Connection!;
        _settings.Change(previous, previous with { LastSync = DateTimeOffset.Now }, value => _settings.Connection = value);
        if (_settings.Error is string error) Status.Show(error, InfoBarSeverity.Warning);
    }

    private async void Upload(object sender, RoutedEventArgs args) => await Transfer("正在检查云端备份…", async dav =>
    {
        bool create = await dav.GetBackupInfoAsync() == null;
        if (create || await AppDialog.Create(this, "覆盖云端备份？", "云端仅保留一份设置，原文件将被替换。", "覆盖").ShowAsync() == ContentDialogResult.Secondary)
        {
            Stage.Text = "正在上传并校验备份…";
            _settings.RefreshLogin();
            await dav.UploadAsync(_settings.Export().ToJsonString(), create);
            Status.Show("已上传设置。");
            Synced();
        }
    });

    private async void Download(object sender, RoutedEventArgs args) => await Transfer("正在下载备份…", async dav =>
    {
        if (await Restore(await dav.DownloadAsync())) Synced();
    });

    private async void Disconnect(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        if (await AppDialog.Create(this, "断开 WebDAV？", "移除本机连接和保存的凭据，保留云端备份。", "断开").ShowAsync() == ContentDialogResult.Secondary)
        {
            SaveConnection(null);
            Status.Show("已断开连接。");
        }
    });
}
