using System.Text.Json;
using System.Text.Json.Nodes;
using WindowPilot.Core;
using WindowPilot.Interop;

namespace WindowPilot.Services;

internal sealed record Preset(int Width, int Height)
{
    public override string ToString() => $"{Width} × {Height}";
}

internal record WindowBounds(int X, int Y, double WidthDip, double HeightDip);

internal sealed partial class Preferences
{
    private readonly string _path = Path.Combine(
        Environment.GetEnvironmentVariable("LOCALAPPDATA")!, "WindowPilot", "settings.json");
    private const int SchemaVersion = 2;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private bool _readOnly;
    private string? _savedJson;
    public int PendingOperations { get; set; }

    public void ClearLocalData()
    {
        var defaults = new Preferences { AutoStart = AutoStart };
        if (!defaults.Save()) throw new InvalidOperationException(defaults.Error);
        try { CredentialStore.Delete(); }
        catch (System.ComponentModel.Win32Exception)
        {
            _savedJson = null;
            if (!Save()) throw new InvalidOperationException("无法清除凭据，原设置也未能恢复。");
            throw new InvalidOperationException("无法清除保存的凭据，已恢复原设置。");
        }
        // 退出时各视图仍会调用 Save，不能写回旧配置。
        _readOnly = true;
    }

    public bool FirstLaunch { get; private set; }
    public string? Error { get; private set; }
    public string Page { get; set; } = "General";
    public WindowBounds? Bounds { get; set; }
    public int[] Bindings { get; set; } = Hotkeys.Defaults;

    public CenteringOptions Centering { get; private set; } = new();
    public List<WindowMatch> Blacklist { get; private set; } = [new("ShellExperienceHost.exe", "Windows.UI.Core.CoreWindow", "Windows 通知中心")];
    public List<WindowMatch> Whitelist { get; private set; } = [];
    public List<SizeRule> Rules { get; private set; } = [];
    public List<WindowMatch> ActiveList => Centering.UseWhitelist ? Whitelist : Blacklist;
    public bool AutoStart { get; set; }
    public string? LoginWarning { get; set; }
    public string Display { get; set; } = "original";

    public bool CenterAfterResize { get; set; } = true;
    public List<Preset> Presets { get; set; } = [new(1800, 1200), new(2100, 1400), new(2400, 1600)];
    public event Action? EntriesChanged;
    public event Action? PresetsChanged;

    public T Change<T>(T previous, T value, Action<T> assign)
    {
        // 回填控件时可能再次触发事件，相同值不重复保存。
        if (!EqualityComparer<T>.Default.Equals(previous, value))
        {
            assign(value);
            if (!Save() && !_readOnly)
            {
                assign(previous);
                value = previous;
            }
        }
        return value;
    }

    public bool EditList<T>(List<T> items, Action<List<T>> edit)
    {
        // 条目以不可变记录替换，保留原顺序即可恢复编辑前的内容。
        var previous = items.ToArray();
        edit(items);
        bool saved = Save();
        if (!saved && !_readOnly)
        {
            items.Clear();
            items.AddRange(previous);
        }
        if (ReferenceEquals(items, Presets)) PresetsChanged?.Invoke();
        else EntriesChanged?.Invoke();
        return saved;
    }

    public async Task<string?> ChangeLoginAsync(bool startup)
    {
        bool oldStartup = AutoStart;
        AutoStart = startup;
        string? error = null;
        // 先验证配置可提交，避免在磁盘写入失败后再次请求提升来回滚任务。
        if (Save())
        {
            try
            {
                await LoginTask.ChangeAsync(startup);
                LoginWarning = null;
            }
            catch (Exception ex) when (LoginTask.IsTaskError(ex))
            {
                AutoStart = oldStartup;
                Save();
                error = LoginTask.Describe(ex);
            }
        }
        else
        {
            AutoStart = oldStartup;
            error = Error;
        }
        return error;
    }

    public void Load()
    {
        FirstLaunch = !File.Exists(_path);
        if (!FirstLaunch)
        {
            try
            {
                var data = JsonNode.Parse(File.ReadAllText(_path)) as JsonObject;
                // 测试阶段不迁移旧版配置。
                FirstLaunch = data?["schemaVersion"]?.GetValue<int>() < SchemaVersion;
                if (!FirstLaunch)
                {
                    Parse(data);
                    _savedJson = data!.ToJsonString(Json);
                    Connection = data?["webDav"]?.Deserialize<DavConnection>(Json);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
            {
                _readOnly = true;
                Centering.Enabled = false;
                Rules = [];
                Error = "无法读取配置或版本不兼容。当前更改仅在本次运行期间生效，原文件已保留。";
            }
        }
    }

    private void Parse(JsonObject? data)
    {
        if (data?["schemaVersion"]?.GetValue<int>() != SchemaVersion)
        {
            throw new JsonException();
        }

        var keys = data["hotkeys"]?.Deserialize<int[]>(Json) ?? Hotkeys.Defaults;
        // 第 2 版早期配置的第三项已停用。
        if (keys.Length == 3) keys = keys[..2];
        if (keys.Length != 2 || keys.Any(key => key != 0 && (key < 256 || key > 4095 || (key & 255) == 0)))
        {
            throw new JsonException();
        }

        // 旧版 bounds 没有保存 DPI，无法还原逻辑尺寸。
        var bounds = data["ui"]?["bounds"];
        Bounds = bounds?["widthDip"] == null ? null : bounds.Deserialize<WindowBounds>(Json);
        if (Bounds is { WidthDip: <= 0 } or { HeightDip: <= 0 })
        {
            throw new JsonException();
        }
        Page = data["ui"]?["page"]?.GetValue<string>() ?? "General";
        Centering = data["centering"]?.Deserialize<CenteringOptions>(Json) ?? Centering;
        Blacklist = data["blacklist"]?.Deserialize<List<WindowMatch>>(Json) ?? Blacklist;
        Whitelist = data["whitelist"]?.Deserialize<List<WindowMatch>>(Json) ?? Whitelist;
        Rules = data["rules"]?.Deserialize<List<SizeRule>>(Json) ?? Rules;
        AutoStart = data["machine"]?["autoStart"]?.GetValue<bool>() ?? false;
        Display = data["machine"]?["display"]?.GetValue<string>() ?? Display;
        if (Centering.Threshold is < 0 or > 100 || Blacklist.Concat(Whitelist).Any(x => x == null)
            || Rules.Any(r => r?.Target == null || (!r.Maximize && (r.Width <= 0 || r.Height <= 0))))
        {
            throw new JsonException();
        }
        var presets = data["presets"]?.Deserialize<List<Preset>>(Json) ?? Presets;
        if (presets.Any(p => p == null || p.Width <= 0 || p.Height <= 0))
        {
            throw new JsonException();
        }
        CenterAfterResize = data["panel"]?["centerAfterResize"]?.GetValue<bool>() ?? true;
        Presets = presets;
        Bindings = keys;
    }

    public DavConnection? Connection { get; set; }

    public bool Save()
    {
        if (!_readOnly)
        {
            var document = Export();
            document["webDav"] = JsonSerializer.SerializeToNode(Connection, Json);
            document["ui"] = JsonSerializer.SerializeToNode(new { Page, Bounds }, Json);
            string json = document.ToJsonString(Json);
            try
            {
                if (json != _savedJson || !File.Exists(_path))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                    File.WriteAllText(_path + ".tmp", json);
                    File.Move(_path + ".tmp", _path, true);
                    _savedJson = json;
                }
                Error = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Error = "无法保存设置，请检查磁盘空间和配置目录的写入权限。";
            }
        }
        return Error == null;
    }
}
