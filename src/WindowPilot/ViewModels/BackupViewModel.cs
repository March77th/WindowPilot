using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using WindowPilot.Interop;
using WindowPilot.Services;

namespace WindowPilot.ViewModels;

internal sealed partial class BackupViewModel(
    Preferences settings, Action<bool> setBusy, Action<string, InfoBarSeverity> notify,
    Func<Task<bool>> confirmUpload, Func<string, Task<bool>> restore) : ObservableObject
{
    [ObservableProperty]
    public partial string Description { get; private set; } = "";

    [ObservableProperty]
    public partial bool Connected { get; private set; }

    public bool Available => !settings.BackupBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Transferring))]
    public partial string Stage { get; private set; } = "";

    public bool Transferring => Stage.Length > 0;

    // 新查询自动取消前一次请求，旧结果不能覆盖当前连接。
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ShowConnectionAsync(CancellationToken token)
    {
        var endpoint = settings.Connection;
        if (endpoint != null && CredentialStore.Read(endpoint) is string password)
        {
            Connected = true;
            string summary = $"{endpoint.Address}\n上次同步　{endpoint.LastSync?.ToLocalTime().ToString("g") ?? "尚未同步"}\n云端备份时间　";
            Description = summary + "正在查询…";
            string time;
            try
            {
                var info = await new DavBackup(endpoint, password, token).GetBackupInfoAsync();
                time = info == null ? "暂无备份" : info.LastModifiedDate?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "服务器未提供";
            }
            catch (Exception ex) when (Expected(ex))
            {
                time = "暂时无法获取";
            }
            if (!token.IsCancellationRequested) Description = summary + time;
        }
        else
        {
            Connected = false;
            Description = endpoint == null ? "尚未连接" : "没有匹配的凭据，请重新测试连接。";
        }
    }

    internal static bool Expected(Exception ex) => ex is IOException or UnauthorizedAccessException or
        COMException or FormatException or HttpRequestException or OperationCanceledException or System.Xml.XmlException or Win32Exception or
        InvalidOperationException or ArgumentException or JsonException;

    internal static string Describe(Exception ex, bool testing = false) => ex switch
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
        settings.BackupBusy = busy;
        setBusy(busy);
        OnPropertyChanged(nameof(Available));
    }

    public async Task RunAsync(Func<Task> operation, CancellationToken token = default)
    {
        if (!settings.BackupBusy)
        {
            SetBusy(true);
            try
            {
                await operation();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                notify("已取消操作。", InfoBarSeverity.Informational);
            }
            catch (Exception ex) when (Expected(ex))
            {
                notify(Describe(ex), InfoBarSeverity.Error);
            }
            finally
            {
                SetBusy(false);
            }
        }
    }

    public void SaveConnection(DavConnection? endpoint, string? password = null)
    {
        // 先写配置，避免保存失败时丢失原凭据。
        var previous = settings.Connection;
        settings.Connection = endpoint;
        if (!settings.Save())
        {
            settings.Connection = previous;
            throw new IOException(settings.Error);
        }
        try
        {
            if (endpoint == null) CredentialStore.Delete();
            else CredentialStore.Write(endpoint, password!);
        }
        catch (Win32Exception)
        {
            settings.Connection = previous;
            if (!settings.Save()) throw new IOException("凭据更新失败，原连接设置未能恢复。");
            throw;
        }
        ShowConnectionCommand.Execute(null);
    }

    [RelayCommand]
    private void Cancel()
    {
        Stage = "正在取消…";
        TransferCommand.Cancel();
    }

    [RelayCommand]
    private Task TransferAsync(string direction, CancellationToken token) => RunAsync(async () =>
    {
        ShowConnectionCommand.Cancel();
        bool upload = direction == "Upload";
        Stage = upload ? "正在检查云端备份…" : "正在下载备份…";
        try
        {
            var endpoint = settings.Connection!;
            var password = CredentialStore.Read(endpoint) ?? throw new InvalidOperationException("请重新验证连接。");
            var dav = new DavBackup(endpoint, password, token);
            if (upload)
            {
                bool create = await dav.GetBackupInfoAsync() == null;
                if (create || await confirmUpload())
                {
                    Stage = "正在上传并校验备份…";
                    settings.RefreshLogin();
                    await dav.UploadAsync(settings.Export().ToJsonString(), create);
                    notify("已上传设置。", InfoBarSeverity.Success);
                    Synced();
                }
            }
            else if (await restore(await dav.DownloadAsync())) Synced();
        }
        finally
        {
            Stage = "";
            ShowConnectionCommand.Execute(null);
        }
    }, token);

    private void Synced()
    {
        var previous = settings.Connection!;
        settings.Change(previous, previous with { LastSync = DateTimeOffset.Now }, value => settings.Connection = value);
        if (settings.Error is string error) notify(error, InfoBarSeverity.Warning);
    }
}
