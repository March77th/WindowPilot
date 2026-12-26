using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace WindowPilot.Services;

internal record DavConnection(string Address, string User, DateTimeOffset? LastSync = null);

internal sealed class WebDav
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(60)
    };
    private readonly AuthenticationHeaderValue _authorization;
    private readonly Uri _directory;
    private Uri File => new(_directory, "settings.json");

    public WebDav(DavConnection connection, string password)
    {
        var server = new Uri(connection.Address, UriKind.Absolute);
        if ((server.Scheme != "https" && server.Scheme != "http") || server.UserInfo.Length != 0 ||
            server.Query.Length != 0 || server.Fragment.Length != 0 || connection.User.Contains(':'))
        {
            throw new FormatException("请输入不含凭据、查询或片段的 WebDAV 目录地址。");
        }
        _directory = new Uri(server.AbsoluteUri.TrimEnd('/') + "/WindowPilot/");
        var bytes = Encoding.UTF8.GetBytes($"{connection.User}:{password}");
        _authorization = new("Basic", Convert.ToBase64String(bytes));
    }

    private async Task<HttpResponseMessage> Send(string method, Uri url, string? json = null, bool? overwrite = null)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        request.Headers.Authorization = _authorization;
        if (json != null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        if (overwrite != null)
        {
            request.Headers.Add("Destination", File.AbsoluteUri);
            request.Headers.Add("Overwrite", overwrite.Value ? "T" : "F");
        }
        return await Client.SendAsync(request);
    }

    public async Task<bool> ExistsAsync()
    {
        using var response = await Send("HEAD", File);
        if (response.StatusCode != HttpStatusCode.NotFound) response.EnsureSuccessStatusCode();
        return response.IsSuccessStatusCode;
    }

    public async Task<string> DownloadAsync()
    {
        using var response = await Send("GET", File);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync();
    }

    private async Task<bool> ReplaceAsync(Uri temp, bool overwrite, string json)
    {
        try
        {
            using var move = await Send("MOVE", temp, overwrite: overwrite);
            if (move.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)
            {
                throw new IOException("服务器不支持或不允许 MOVE，无法安全替换云端备份。");
            }
            move.EnsureSuccessStatusCode();
            if (move.StatusCode is not (HttpStatusCode.Created or HttpStatusCode.NoContent))
            {
                throw new IOException("服务器未确认文件替换。");
            }
            return true;
        }
        catch (Exception ex) when (ex is TaskCanceledException or HttpRequestException { StatusCode: null })
        {
            // 回读一致也可能是旧备份与本次相同，仍需清理临时文件。
            try
            {
                if (await DownloadAsync() != json) throw new IOException("传输中断，云端备份与本次上传不一致。", ex);
            }
            catch (HttpRequestException read) when (read.StatusCode == HttpStatusCode.NotFound)
            {
                throw new IOException("传输中断，未在云端找到正式备份，请重新上传。", read);
            }
            catch (Exception read) when (read is HttpRequestException or TaskCanceledException)
            {
                throw new IOException("传输中断，无法确认上传结果，请检查云端备份。", read);
            }
            return false;
        }
    }

    public async Task TestAsync()
    {
        using var make = await Send("MKCOL", _directory);
        if (make.StatusCode != HttpStatusCode.MethodNotAllowed) make.EnsureSuccessStatusCode();
        await TransferAsync($"{{\"probe\":\"{Guid.NewGuid():N}\"}}", null);
    }

    private async Task DeleteTempAsync(Uri temp)
    {
        using var delete = await Send("DELETE", temp);
        if (delete.StatusCode != HttpStatusCode.NotFound) delete.EnsureSuccessStatusCode();
    }

    // 写入临时文件并回读校验。只有正式上传才执行同目录 MOVE。
    public async Task TransferAsync(string json, bool? overwrite)
    {
        var temp = new Uri(_directory, $"{Guid.NewGuid():N}.tmp");
        using var put = await Send("PUT", temp, json);
        put.EnsureSuccessStatusCode();
        bool moveConfirmed = false;
        try
        {
            using var check = await Send("GET", temp);
            check.EnsureSuccessStatusCode();
            if (await check.Content.ReadAsStringAsync() != json) throw new IOException("远程文件校验失败。");
            if (overwrite != null)
            {
                moveConfirmed = await ReplaceAsync(temp, overwrite.Value, json);
            }
        }
        catch (Exception failure) when (failure is IOException or HttpRequestException or TaskCanceledException)
        {
            try
            {
                await DeleteTempAsync(temp);
            }
            catch (Exception cleanup) when (cleanup is HttpRequestException or TaskCanceledException)
            {
                throw new IOException($"{failure.Message} 临时文件清理失败。", failure);
            }
            throw;
        }
        if (!moveConfirmed) await DeleteTempAsync(temp);
    }
}
