using CommunityToolkit.Mvvm.Input;
using WindowPilot.ViewModels;
using static WindowPilot.ViewModels.BackupViewModel;
using CommunityToolkit.WinUI;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using WindowPilot.Services;

namespace WindowPilot.Views;

public sealed partial class BackupPage : Page
{
    private readonly Preferences _settings;
    private readonly Hotkeys _hotkeys;
    private readonly WindowId _window;
    private readonly Action _refresh;
    private BackupViewModel Model { get; }
    private IAsyncRelayCommand ImportCommand { get; }
    private IAsyncRelayCommand ExportCommand { get; }
    private IAsyncRelayCommand ConfigureCommand { get; }
    private IAsyncRelayCommand DisconnectCommand { get; }

    internal BackupPage(WindowId window, Preferences settings, Hotkeys hotkeys, Action refresh, Action<bool> setBusy)
    {
        InitializeComponent();
        _window = window;
        _settings = settings;
        _hotkeys = hotkeys;
        _refresh = refresh;
        Model = new(settings, busy =>
        {
            setBusy(busy);
            if (busy) Status.IsOpen = false;
        }, Status.Show, ConfirmUploadAsync, Restore);
        ImportCommand = new AsyncRelayCommand(() => Model.RunAsync(ImportAsync));
        ExportCommand = new AsyncRelayCommand(() => Model.RunAsync(ExportAsync));
        ConfigureCommand = new AsyncRelayCommand(() => Model.RunAsync(ConfigureAsync));
        DisconnectCommand = new AsyncRelayCommand(() => Model.RunAsync(DisconnectAsync));
        Loaded += (_, _) => Model.ShowConnectionCommand.Execute(null);
        Unloaded += (_, _) => Model.ShowConnectionCommand.Cancel();
    }

    private async Task<bool> ConfirmUploadAsync() =>
        await AppDialog.Create(this, "覆盖云端备份？", "云端仅保留一份设置，原文件将被替换。", "覆盖").ShowAsync() == ContentDialogResult.Secondary;

    private async Task ExportAsync()
    {
        var picker = new FileSavePicker(_window)
        {
            SuggestedStartLocation = PickerLocationId.Desktop,
            SuggestedFileName = "WindowPilot_Backup",
            DefaultFileExtension = ".json"
        };
        picker.FileTypeChoices.Add("JSON 文件", new List<string> { ".json" });
        var file = await picker.PickSaveFileAsync();
        if (file != null)
        {
            _settings.RefreshLogin();
            await _settings.ExportFileAsync(file.Path);
            Status.Show("已导出设置。");
        }
    }

    private async Task ImportAsync()
    {
        var picker = new FileOpenPicker(_window);
        picker.FileTypeFilter.Add(".json");
        var file = await picker.PickSingleFileAsync();
        if (file != null) await Restore(await File.ReadAllTextAsync(file.Path));
    }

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

    private async Task ConfigureAsync()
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
        var testing = new AsyncRelayCommand(async token =>
        {
            dialog.IsSecondaryButtonEnabled = false;
            address.IsEnabled = user.IsEnabled = password.IsEnabled = false;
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
                address.IsEnabled = user.IsEnabled = password.IsEnabled = true;
            }
        });
        test.Command = testing;
        dialog.Closing += (_, _) => testing.Cancel();
        if (await dialog.ShowAsync() == ContentDialogResult.Secondary)
        {
            Model.SaveConnection(new DavConnection(address.Text.Trim(), user.Text), password.Password);
            Status.Show("连接已保存。");
        }
    }

    private async Task DisconnectAsync()
    {
        if (await AppDialog.Create(this, "断开 WebDAV？", "移除本机连接和保存的凭据，保留云端备份。", "断开").ShowAsync() == ContentDialogResult.Secondary)
        {
            Model.SaveConnection(null);
            Status.Show("已断开连接。");
        }
    }
}
