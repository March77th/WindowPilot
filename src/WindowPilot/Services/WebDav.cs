using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace WindowPilot.Services;

internal record DavConnection(string Address, string User, DateTimeOffset? LastSync = null);

internal sealed class WebDav
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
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
            server.Query.Length != 0 || server.Fragment.Length != 0)
        {
            throw new FormatException("请输入不含凭据、查询或片段的 WebDAV 目录地址。");
        }
        if (connection.User.Contains(':')) throw new FormatException("WebDAV 用户名不能包含冒号。");
        _directory = new Uri(server.AbsoluteUri.TrimEnd('/') + "/WindowPilot/");
        var bytes = Encoding.UTF8.GetBytes($"{connection.User}:{password}");
        _authorization = new("Basic", Convert.ToBase64String(bytes));
    }

    private async Task<HttpResponseMessage> Send(string method, Uri url, string? json = null,
        Uri? destination = null, bool overwrite = false, bool headersOnly = false)
    {
        for (int redirects = 0; ; redirects++)
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), url);
            request.Headers.Authorization = _authorization;
            if (json != null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            if (destination != null)
            {
                // MOVE 的目标与重定向后的源文件始终在同一目录。
                request.Headers.Add("Destination", new Uri(url, destination.Segments[^1]).AbsoluteUri);
                request.Headers.Add("Overwrite", overwrite ? "T" : "F");
            }
            var response = await Client.SendAsync(request, headersOnly
                ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead);
            if ((int)response.StatusCode is not (301 or 302 or 307 or 308) &&
                !(response.StatusCode == HttpStatusCode.SeeOther && method is "GET" or "HEAD"))
            {
                return response;
            }
            using (response)
            {
                if (redirects >= 5) throw new IOException("WebDAV 重定向次数过多，请填写最终目录地址。");
                var location = response.Headers.Location;
                if (location == null || !Uri.TryCreate(url, location, out var next) ||
                    next.Scheme != url.Scheme || next.IdnHost != url.IdnHost || next.Port != url.Port ||
                    next.UserInfo.Length != 0 || next.Query.Length != 0 || next.Fragment.Length != 0)
                    throw new IOException("WebDAV 重定向地址不安全或无效，请直接填写最终目录地址。");
                // 禁止把临时文件的写入或删除重定向到正式备份。
                if (method is not ("GET" or "HEAD") && next.Segments[^1].TrimEnd('/') != url.Segments[^1].TrimEnd('/'))
                    throw new IOException("WebDAV 重定向改变了目标名称，已停止写入。");
                url = next;
            }
        }
    }

    public Task<bool> ExistsAsync() => ExistsAsync(File);

    private async Task<bool> ExistsAsync(Uri url)
    {
        using var head = await Send("HEAD", url);
        if (head.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)
        {
            using var get = await Send("GET", url, headersOnly: true);
            return Exists(get);
        }
        return Exists(head);

        static bool Exists(HttpResponseMessage response)
        {
            if (response.StatusCode != HttpStatusCode.NotFound) response.EnsureSuccessStatusCode();
            return response.IsSuccessStatusCode;
        }
    }

    public Task<string> DownloadAsync() => ReadAsync(File);

    private async Task<string> ReadAsync(Uri url)
    {
        using var response = await Send("GET", url);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync();
    }

    private async Task<bool> ReplaceAsync(Uri temp, Uri destination, bool overwrite, string json)
    {
        try
        {
            using var move = await Send("MOVE", temp, destination: destination, overwrite: overwrite);
            if (move.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented or HttpStatusCode.Forbidden)
            {
                throw new IOException("服务器不支持或不允许 MOVE，无法安全替换云端备份。");
            }
            // 连接在响应头之前断开时，HTTP 客户端可能重发已完成的 MOVE。
            if (move.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.PreconditionFailed &&
                !await ExistsAsync(temp) && await ReadAsync(destination) == json)
                return true;
            if (move.StatusCode == HttpStatusCode.PreconditionFailed)
                throw new IOException(overwrite ? "服务器拒绝 MOVE 覆盖，请检查目录权限。" : "目标已存在，请重新检查后再上传。");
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
                if (await ReadAsync(destination) != json) throw new IOException("传输中断，远程文件与本次上传不一致。", ex);
            }
            catch (HttpRequestException read) when (read.StatusCode == HttpStatusCode.NotFound)
            {
                throw new IOException("传输中断，未找到目标文件，请重试。", read);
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
        if (make.StatusCode == HttpStatusCode.Conflict)
            throw new IOException("无法创建 WindowPilot 目录，请确认填写的 WebDAV 上级目录已存在。");
        if (make.StatusCode != HttpStatusCode.MethodNotAllowed) make.EnsureSuccessStatusCode();
        // 两次上传都只操作随机文件，分别验证新建和覆盖。
        await WithTempAsync(async probe =>
        {
            await UploadAsync(probe, "{}", false);
            if (!await ExistsAsync(probe)) throw new IOException("无法检测刚创建的 WebDAV 文件。");
            string json = $"{{\"probe\":\"{Guid.NewGuid():N}\"}}";
            await UploadAsync(probe, json, true);
            if (await ReadAsync(probe) != json) throw new IOException("WebDAV 覆盖后内容不一致。");
            return false;
        });
    }

    private async Task DeleteTempAsync(Uri temp)
    {
        using var delete = await Send("DELETE", temp);
        if (delete.StatusCode != HttpStatusCode.NotFound) delete.EnsureSuccessStatusCode();
    }

    public Task TransferAsync(string json, bool overwrite) => UploadAsync(File, json, overwrite);

    private Task UploadAsync(Uri destination, string json, bool overwrite) => WithTempAsync(async temp =>
    {
        using var put = await Send("PUT", temp, json);
        put.EnsureSuccessStatusCode();
        if (await ReadAsync(temp) != json) throw new IOException("远程文件校验失败。");
        return await ReplaceAsync(temp, destination, overwrite, json);
    });

    // 仅在 MOVE 明确成功、源文件已移走时省略删除。
    private async Task WithTempAsync(Func<Uri, Task<bool>> operation)
    {
        var temp = new Uri(_directory, $"{Guid.NewGuid():N}.tmp");
        bool moved;
        try
        {
            moved = await operation(temp);
        }
        catch (Exception failure) when (failure is IOException or HttpRequestException or TaskCanceledException)
        {
            try
            {
                await DeleteTempAsync(temp);
            }
            catch (Exception cleanup) when (cleanup is IOException or HttpRequestException or TaskCanceledException)
            {
                throw new IOException($"{failure.Message} 临时文件清理失败。", failure);
            }
            throw;
        }
        if (!moved) await DeleteTempAsync(temp);
    }
}
