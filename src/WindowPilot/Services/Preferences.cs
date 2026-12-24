using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using WindowPilot.Core;

namespace WindowPilot.Services;

internal sealed record Preset(int Width, int Height)
{
    public override string ToString() => $"{Width} × {Height}";
}

internal record WindowBounds(int X, int Y, int Width, int Height);

internal sealed class Preferences
{
    private readonly string _path = Path.Combine(
        Environment.GetEnvironmentVariable("LOCALAPPDATA")!, "WindowPilot", "settings.json");
    private JsonObject _document = new() { ["schemaVersion"] = 1, ["general"] = new JsonObject() };
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private bool _readOnly;

    public bool FirstLaunch { get; private set; }
    public string? Error { get; private set; }
    public ElementTheme Theme { get; set; } = ElementTheme.Light;
    public string Page { get; set; } = "General";
    public WindowBounds? Bounds { get; set; }
    public int[] Bindings { get; set; } = Hotkeys.Defaults;

    public CenteringOptions Centering { get; private set; } = new();
    public List<WindowMatch> Blacklist { get; private set; } = [new("ShellExperienceHost.exe", "Windows.UI.Core.CoreWindow", "Windows 通知中心")];
    public List<WindowMatch> Whitelist { get; private set; } = [];
    public List<SizeRule> Rules { get; private set; } = [];
    public List<WindowMatch> ActiveList => Centering.UseWhitelist ? Whitelist : Blacklist;
    public bool AutoStart { get; set; }
    public bool Administrator { get; set; }
    public string? LoginWarning { get; set; }
    public string Display { get; set; } = "original";

    public bool CenterAfterResize { get; set; } = true;
    public List<Preset> Presets { get; set; } = [new(1800, 1200), new(2100, 1400), new(2400, 1600)];
    public event Action? EntriesChanged;
    public event Action? PresetsChanged;

    public void SavePresets()
    {
        Save();
        PresetsChanged?.Invoke();
    }

    public bool SaveEntries()
    {
        bool saved = Save();
        EntriesChanged?.Invoke();
        return saved;
    }

    public async Task<string?> ChangeLoginAsync(bool startup, bool admin)
    {
        bool oldStartup = AutoStart, oldAdmin = Administrator;
        AutoStart = startup;
        Administrator = admin;
        string? error = null;
        // 先验证配置可提交，避免在磁盘写入失败后再次请求提升来回滚任务。
        if (Save())
        {
            try
            {
                await LoginTask.ChangeAsync(startup, admin);
                LoginWarning = null;
            }
            catch (Exception ex) when (LoginTask.IsTaskError(ex))
            {
                AutoStart = oldStartup;
                Administrator = oldAdmin;
                Save();
                error = ex is System.ComponentModel.Win32Exception { NativeErrorCode: 1223 }
                    ? "已取消授权，保留原设置。" : ex.Message;
            }
        }
        else
        {
            AutoStart = oldStartup;
            Administrator = oldAdmin;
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
                if (data?["schemaVersion"]?.GetValue<int>() != 1 || data["general"] is not JsonObject general
                    || !Enum.TryParse<ElementTheme>(general["theme"]?.GetValue<string>(), out var theme)
                    || !Enum.IsDefined(theme))
                {
                    throw new JsonException();
                }

                var keys = data["hotkeys"]?.Deserialize<int[]>(Json) ?? Hotkeys.Defaults;
                if (keys.Length != 3 || keys.Any(key => key != 0 && (key < 256 || key > 4095 || (key & 255) == 0)))
                {
                    throw new JsonException();
                }

                Bounds = data["ui"]?["bounds"]?.Deserialize<WindowBounds>(Json);
                if (Bounds is { Width: <= 0 } or { Height: <= 0 })
                {
                    throw new JsonException();
                }
                Page = data["ui"]?["page"]?.GetValue<string>() ?? "General";
                Centering = data["centering"]?.Deserialize<CenteringOptions>(Json) ?? Centering;
                Blacklist = data["blacklist"]?.Deserialize<List<WindowMatch>>(Json) ?? Blacklist;
                Whitelist = data["whitelist"]?.Deserialize<List<WindowMatch>>(Json) ?? Whitelist;
                Rules = data["rules"]?.Deserialize<List<SizeRule>>(Json) ?? Rules;
                Administrator = data["machine"]?["administrator"]?.GetValue<bool>() ?? false;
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
                _document = data;
                Bindings = keys;
                Theme = theme;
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

    public bool Save()
    {
        if (!_readOnly)
        {
            _document["general"]!["theme"] = Theme.ToString();
            _document["centering"] = JsonSerializer.SerializeToNode(Centering, Json);
            _document["blacklist"] = JsonSerializer.SerializeToNode(Blacklist, Json);
            _document["whitelist"] = JsonSerializer.SerializeToNode(Whitelist, Json);
            _document["rules"] = JsonSerializer.SerializeToNode(Rules, Json);
            _document["machine"] ??= new JsonObject();
            _document["machine"]!["autoStart"] = AutoStart;
            _document["machine"]!["administrator"] = Administrator;
            _document["machine"]!["display"] = Display;
            _document["hotkeys"] = JsonSerializer.SerializeToNode(Bindings, Json);
            _document["presets"] = JsonSerializer.SerializeToNode(Presets, Json);
            _document["panel"] = JsonSerializer.SerializeToNode(new { CenterAfterResize }, Json);
            _document["ui"] = JsonSerializer.SerializeToNode(new { Page, Bounds }, Json);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                File.WriteAllText(_path + ".tmp", _document.ToJsonString(Json));
                File.Move(_path + ".tmp", _path, true);
                Error = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Error = "无法保存设置，请检查配置目录的写入权限。";
            }
        }
        return Error == null;
    }
}
