using System.Net;
using System.Text;
using WebDav;

namespace WindowPilot.Services;

internal record DavConnection(string Address, string User, DateTimeOffset? LastSync = null);

internal sealed class DavBackup
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(60);
    private static readonly WebDavClient Client = new(new HttpClient(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    }) { Timeout = RequestTimeout });

    private readonly KeyValuePair<string, string>[] _headers;
    private readonly CancellationToken _token;
    private readonly Uri _server;
    private readonly Uri _directory;
    private readonly Uri _file;

    public DavBackup(DavConnection connection, string password, CancellationToken token)
    {
        var server = new Uri(connection.Address, UriKind.Absolute);
        if ((server.Scheme != "https" && server.Scheme != "http") || server.UserInfo.Length != 0 ||
            server.Query.Length != 0 || server.Fragment.Length != 0)
        {
            throw new FormatException("请输入不含凭据、查询或片段的 WebDAV 目录地址。");
        }
        if (connection.User.Contains(':')) throw new FormatException("WebDAV 用户名不能包含冒号。");
        _server = new Uri(server.AbsoluteUri.TrimEnd('/') + "/");
        _directory = new Uri(_server, "WindowPilot/");
        _file = new Uri(_directory, "settings.json");
        _token = token;
        // 只在本次连接的请求中携带凭据，避免修改共享客户端。
        var bytes = Encoding.UTF8.GetBytes($"{connection.User}:{password}");
        _headers = [new("Authorization", $"Basic {Convert.ToBase64String(bytes)}")];
    }

    private static void EnsureSuccess(WebDavResponse response)
    {
        if (!response.IsSuccessful)
            throw new HttpRequestException(null, null, (HttpStatusCode)response.StatusCode);
    }

    private Task<PropfindResponse> InspectAsync(Uri url) => Client.Propfind(url, new PropfindParameters
    {
        ApplyTo = ApplyTo.Propfind.ResourceOnly,
        Headers = _headers,
        CancellationToken = _token
    });

    public async Task TestAsync()
    {
        var response = await InspectAsync(_server);
        EnsureSuccess(response);
        if (response.Resources.FirstOrDefault()?.IsCollection != true)
            throw new IOException("WebDAV 目录不可用");
    }

    public async Task<WebDavResource?> GetBackupInfoAsync()
    {
        var response = await InspectAsync(_file);
        if (response.StatusCode == 404) return null;
        EnsureSuccess(response);
        return response.Resources.FirstOrDefault() ?? throw new IOException("无法读取云端备份信息。");
    }

    public async Task<string> DownloadAsync()
    {
        // 组件收到响应头就返回，超时需要覆盖正文读取。
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_token);
        request.CancelAfter(RequestTimeout);
        using var response = await Client.GetFileResponse(_file, translate: false,
            new GetFileParameters { Headers = _headers, CancellationToken = request.Token });
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(request.Token);
    }

    public async Task UploadAsync(string json, bool create)
    {
        if (create)
        {
            var folder = await Client.Mkcol(_directory,
                new MkColParameters { Headers = _headers, CancellationToken = _token });
            // 目录已存在时允许继续上传。
            if (folder.StatusCode != 405) EnsureSuccess(folder);
        }

        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        var upload = await Client.PutFile(_file, content,
            new PutFileParameters { Headers = _headers, CancellationToken = _token });
        EnsureSuccess(upload);
        if (await DownloadAsync() != json)
            throw new IOException("云端内容与本次上传不一致，请检查备份。");
    }
}
