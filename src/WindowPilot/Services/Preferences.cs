using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using WindowPilot.Core;
using WindowPilot.Interop;

namespace WindowPilot.Services;

internal sealed record Preset(int Width, int Height)
{
    public override string ToString() => $"{Width} × {Height}";
}

[JsonConverter(typeof(JsonStringEnumConverter<AppTheme>))]
internal enum AppTheme { Light, Dark, System }

[JsonConverter(typeof(JsonStringEnumConverter<WindowMaterial>))]
internal enum WindowMaterial { Solid, Mica, Acrylic }

internal record WindowBounds(int X, int Y, double WidthDip, double HeightDip);

internal sealed partial class Preferences
{
    private readonly string _path = Path.Combine(
        Environment.GetEnvironmentVariable("LOCALAPPDATA")!, "WindowPilot", "settings.json");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private bool _skipSave;
    private string? _savedJson;
    public bool BackupBusy { get; set; }

    public async Task ClearLocalDataAsync()
    {
        if (_skipSave) throw new InvalidOperationException(Error);

        await LoginTask.StartReplacementAsync();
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
        _skipSave = true;
    }

    public bool FirstLaunch { get; private set; }
    public string? RecoveredFile { get; private set; }
    public string? Error { get; private set; }
    public AppTheme Theme { get; private set; }
    public event Action? ThemeChanged;

    public void ChangeTheme(AppTheme value)
    {
        var previous = Theme;
        if (Change(previous, value, theme => Theme = theme) != previous)
            ThemeChanged?.Invoke();
    }

    public WindowMaterial Material { get; set; } = WindowMaterial.Acrylic;
    public event Action? MaterialChanged;

    public void ChangeMaterial(WindowMaterial value)
    {
        var previous = Material;
        if (Change(previous, value, material => Material = material) != previous)
            MaterialChanged?.Invoke();
    }

    public string Page { get; set; } = "General";
    public WindowBounds? Bounds { get; set; }
    public int[] Bindings { get; set; } = Hotkeys.Defaults;

    public CenteringOptions Centering { get; private set; } = new();
    public List<WindowMatch> Blacklist { get; private set; } = [new("ShellExperienceHost.exe", "Windows.UI.Core.CoreWindow", "Windows 通知中心")];
    public List<WindowMatch> Whitelist { get; private set; } = [];
    public List<SizeRule> Rules { get; private set; } = [];
    public SizeRule? FindRule(string process, string className, string title, bool includeDisabled = false) =>
        Rules.Where(r => (r.Enabled || includeDisabled) && r.Target.Matches(process, className, title))
            .OrderByDescending(r => r.Enabled).ThenByDescending(r => r.Target.Mode).FirstOrDefault();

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
            if (!Save())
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
        if (!saved)
        {
            items.Clear();
            items.AddRange(previous);
        }
        if (ReferenceEquals(items, Presets)) PresetsChanged?.Invoke();
        else EntriesChanged?.Invoke();
        return saved;
    }

    // 其他管理员可能在当前会话运行期间更改全局任务。
    public void RefreshLogin()
    {
        try
        {
            AutoStart = LoginTask.Read();
            LoginWarning = null;
        }
        catch (Exception ex) when (LoginTask.IsTaskError(ex))
        {
            LoginWarning = $"未能核对开机自启：{LoginTask.Describe(ex)}";
        }
    }

    public string? ChangeLogin(bool startup)
    {
        bool oldStartup = AutoStart;
        AutoStart = startup;
        string? error = null;
        // 配置保存成功后再修改登录任务。
        if (Save())
        {
            try
            {
                LoginTask.Change(startup);
                LoginWarning = null;
            }
            catch (Exception ex) when (LoginTask.IsTaskError(ex))
            {
                AutoStart = oldStartup;
                RefreshLogin();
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

    private static JsonObject ReadDocument(string json) =>
        JsonNode.Parse(json, documentOptions: new() { AllowDuplicateProperties = false }) as JsonObject
        ?? throw new JsonException();

    public static Preferences Load()
    {
        var settings = new Preferences();
        string path = settings._path;
        try
        {
            string json = File.ReadAllText(path);
            try
            {
                var data = ReadDocument(json);
                settings.Parse(data);
                settings._savedJson = data.ToJsonString(Json);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
            {
                // 丢弃已解析的部分字段，保留历次损坏文件。
                string backup = Path.ChangeExtension(path, "corrupt.json");
                for (int i = 1; File.Exists(backup); i++)
                    backup = Path.ChangeExtension(path, $"corrupt.{i}.json");
                File.Move(path, backup);
                settings = new Preferences { FirstLaunch = true, RecoveredFile = Path.GetFileName(backup) };
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            settings.FirstLaunch = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            settings = new Preferences { _skipSave = true, Error = "无法读取或保留配置文件，请检查文件占用和权限后重启。" };
        }
        return settings;
    }

    private void Parse(JsonObject data, Preferences? local = null)
    {
        // 缺失字段在本地取默认值，恢复备份时沿用当前值。空列表是有效值。
        bool found = false;
        T Read<T>(JsonObject? group, string key, T fallback)
        {
            if (group != null && group.TryGetPropertyValue(key, out var value))
            {
                found = true;
                return (value ?? throw new JsonException()).Deserialize<T>(Json) ?? throw new JsonException();
            }
            return fallback;
        }

        JsonObject? Group(string key) => data.TryGetPropertyValue(key, out var node)
            ? node as JsonObject ?? throw new JsonException() : null;

        if (local == null)
        {
            var ui = Group("ui");
            Bounds = ui?["bounds"]?.Deserialize<WindowBounds>(Json);
            if (Bounds is { WidthDip: <= 0 } or { HeightDip: <= 0 }) throw new JsonException();
            Page = Read(ui, "page", Page);
            Connection = data["webDav"]?.Deserialize<DavConnection>(Json);
        }

        var current = local ?? this;
        var options = Group("centering");
        Centering.Enabled = Read(options, "enabled", current.Centering.Enabled);
        Centering.FilterSmall = Read(options, "filterSmall", current.Centering.FilterSmall);
        Centering.Threshold = Read(options, "threshold", current.Centering.Threshold);
        Centering.UseWhitelist = Read(options, "useWhitelist", current.Centering.UseWhitelist);
        var machine = Group("machine");
        Blacklist = Read(data, "blacklist", current.Blacklist);
        Whitelist = Read(data, "whitelist", current.Whitelist);
        Rules = Read(data, "rules", current.Rules);
        Presets = Read(data, "presets", current.Presets);
        Bindings = Read(data, "hotkeys", current.Bindings);
        AutoStart = Read(machine, "autoStart", current.AutoStart);
        Display = Read(machine, "display", current.Display);
        // 预览版已移除的材质按默认值读取，保留其余配置。
        if (data["material"]?.ToString() == "MicaAlt") data["material"] = nameof(WindowMaterial.Acrylic);
        Theme = Read(data, "theme", current.Theme);
        Material = Read(data, "material", current.Material);
        if (!Enum.IsDefined(Theme) || !Enum.IsDefined(Material)) throw new JsonException();
        CenterAfterResize = Read(Group("panel"), "centerAfterResize", current.CenterAfterResize);

        if (local != null && !found) throw new JsonException();
        if (Bindings.Length != 2 || Bindings.Any(key => key != 0 && (key < 256 || key > 4095 || (key & 255) == 0)))
            throw new JsonException();
        static bool InvalidTarget(WindowMatch? item) =>
            item == null || string.IsNullOrWhiteSpace(item.Process) || string.IsNullOrWhiteSpace(item.ClassName)
            || !Enum.IsDefined(item.Mode) || (item.Mode == TitleMode.Any ? item.Title != "" : string.IsNullOrWhiteSpace(item.Title))
            || item.Note == null || new StringInfo(item.Note).LengthInTextElements > 20;

        if (Centering.Threshold is < 0 or > 100 || Blacklist.Concat(Whitelist).Any(InvalidTarget)
            || Rules.Any(r => r == null || InvalidTarget(r.Target) || (!r.Maximize && (r.Width <= 0 || r.Height <= 0)))
            || Presets.Any(p => p == null || p.Width <= 0 || p.Height <= 0))
            throw new JsonException();
    }

    public DavConnection? Connection { get; set; }

    // 本地和备份共用这些字段，本机界面和连接信息只在 Save 中追加。
    private JsonObject SharedSettings() => JsonSerializer.SerializeToNode(new
    {
        Theme, Material, Centering, Blacklist, Whitelist, Rules, Presets,
        panel = new { CenterAfterResize },
        hotkeys = Bindings,
        machine = new { AutoStart, Display }
    }, Json)!.AsObject();

    public bool Save()
    {
        if (!_skipSave)
        {
            var document = SharedSettings();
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
