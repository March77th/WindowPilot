using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;

namespace WindowPilot.Services;

internal record DavConnection(string Address, string User, DateTimeOffset? LastSync = null);

internal sealed record RemoteFile(string? ETag, DateTimeOffset? LastModified);

internal sealed class WebDav
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(60)
    };
    private readonly AuthenticationHeaderValue _authorization;
    private readonly CancellationToken _token;
    private readonly Uri _directory;
    private Uri File => new(_directory, "settings.json");

    public WebDav(DavConnection connection, string password, CancellationToken token = default)
    {
        _token = token;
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
        Uri? destination = null, bool overwrite = false, bool headersOnly = false,
        string? match = null, bool finish = false)
    {
        for (int redirects = 0; ; redirects++)
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), url);
            request.Headers.Authorization = _authorization;
            if (method == "PROPFIND") request.Headers.Add("Depth", "0");
            if (match != null) request.Headers.TryAddWithoutValidation("If-Match", match);
            if (json != null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            if (destination != null)
            {
                // MOVE 的目标与重定向后的源文件始终在同一目录。
                request.Headers.Add("Destination", new Uri(url, destination.Segments[^1]).AbsoluteUri);
                request.Headers.Add("Overwrite", overwrite ? "T" : "F");
            }
            var response = await Client.SendAsync(request, headersOnly
                ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead,
                finish ? CancellationToken.None : _token);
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

    public Task<RemoteFile?> InspectAsync() => InspectAsync(File);

    public Task<RemoteFile?> GetBackupInfoAsync() => ReadHeadersAsync(File);

    private async Task<RemoteFile?> ReadHeadersAsync(Uri url)
    {
        using var head = await Send("HEAD", url);
        using var fallback = head.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented
            ? await Send("GET", url, headersOnly: true) : null;
        var response = fallback ?? head;
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();

        string? tag = response.Headers.ETag is { IsWeak: false } etag ? etag.ToString() : null;
        return new RemoteFile(tag, response.Content.Headers.LastModified);
    }

    private async Task<RemoteFile?> InspectAsync(Uri url)
    {
        var file = await ReadHeadersAsync(url);
        // 坚果云的 HEAD 不返回版本号，If-Match 需要 getetag 的原始值。
        if (file != null && url.IdnHost.Equals("dav.jianguoyun.com", StringComparison.OrdinalIgnoreCase))
        {
            using var props = await Send("PROPFIND", url);
            props.EnsureSuccessStatusCode();
            var xml = XDocument.Parse(await props.Content.ReadAsStringAsync());
            var tag = xml.Descendants(XName.Get("getetag", "DAV:")).FirstOrDefault()?.Value.Trim();
            if (string.IsNullOrEmpty(tag) || tag.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_'))
                throw new IOException("未能读取坚果云文件版本，请重新检查云端备份。");
            file = file with { ETag = tag };
        }
        return file;
    }

    public Task<string> DownloadAsync() => ReadAsync(File);

    private async Task<string> ReadAsync(Uri url, bool verify = false)
    {
        using var response = await Send("GET", url, finish: verify);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync();
    }

    public async Task TestAsync()
    {
        using var make = await Send("MKCOL", _directory);
        if (make.StatusCode == HttpStatusCode.Conflict)
            throw new IOException("无法创建 WindowPilot 目录，请确认填写的 WebDAV 上级目录已存在。");
        if (make.StatusCode != HttpStatusCode.MethodNotAllowed) make.EnsureSuccessStatusCode();

        // 仅使用默认配置和随机文件名，不上传用户数据。
        await WithTempAsync(".json", async probe =>
        {
            var sample = new Preferences();
            await UploadAsync(probe, sample.Export().ToJsonString(), null);
            var current = await InspectAsync(probe) ?? throw new IOException("找不到刚创建的测试文件。");
            sample.Bindings = [0, 0];
            await UploadAsync(probe, sample.Export().ToJsonString(), current);
            return false;
        });
    }

    public Task TransferAsync(string json, RemoteFile? current) => UploadAsync(File, json, current);

    private async Task UploadAsync(Uri url, string json, RemoteFile? current)
    {
        if (current?.ETag != null)
        {
            await CommitAsync(url, json, current, null);
        }
        else
        {
            // 首次创建坚持使用 MOVE + Overwrite:F，坚果云会忽略 PUT 的 If-None-Match:*。
            await WithTempAsync(".tmp", async temp =>
            {
                using var put = await Send("PUT", temp, json);
                put.EnsureSuccessStatusCode();
                if (await ReadAsync(temp) != json) throw new IOException("远程临时文件校验失败。");
                return await CommitAsync(url, json, current, temp);
            });
        }
    }

    private async Task<bool> CommitAsync(Uri url, string json, RemoteFile? current, Uri? temp)
    {
        _token.ThrowIfCancellationRequested();
        bool moved = false;
        try
        {
            using var result = temp == null
                ? await Send("PUT", url, json, match: current!.ETag)
                : await Send("MOVE", temp, destination: url, overwrite: current != null);
            if (result.StatusCode == HttpStatusCode.PreconditionFailed ||
                (current == null && result.StatusCode == HttpStatusCode.Conflict))
                throw new IOException("云端文件已变化，请重新确认后再上传。");
            if (result.StatusCode == HttpStatusCode.Conflict)
                throw new IOException("服务器拒绝覆盖，请检查目录和写入权限。");
            result.EnsureSuccessStatusCode();
            moved = temp != null && result.StatusCode is HttpStatusCode.Created or HttpStatusCode.NoContent;
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException { StatusCode: null or HttpStatusCode.NotFound })
        {
            // 响应丢失时服务端可能已提交，不能直接重发覆盖请求。
        }

        string actual;
        try
        {
            actual = await ReadAsync(url, verify: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            throw new IOException("无法确认上传结果，请检查云端备份后再试。", ex);
        }
        if (actual != json) throw new IOException("云端内容与本次上传不一致，请检查备份。");
        return moved;
    }

    private async Task WithTempAsync(string extension, Func<Uri, Task<bool>> operation)
    {
        var temp = new Uri(_directory, $"{Guid.NewGuid():N}{extension}");
        bool moved = false;
        Exception? failure = null;
        try
        {
            moved = await operation(temp);
        }
        catch (Exception ex)
        {
            failure = ex;
            throw;
        }
        finally
        {
            if (!moved)
            {
                try
                {
                    using var delete = await Send("DELETE", temp, finish: true);
                    if (delete.StatusCode != HttpStatusCode.NotFound) delete.EnsureSuccessStatusCode();
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
                {
                    throw new IOException($"{failure?.Message} 临时文件清理失败：{temp.Segments[^1]}。", failure ?? ex);
                }
            }
        }
    }
}
