using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;

namespace WindowPilot.Services;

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
                _document = data;
                Bindings = keys;
                Theme = theme;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
            {
                _readOnly = true;
                Error = "无法读取配置或版本不兼容。当前更改仅在本次运行期间生效，原文件已保留。";
            }
        }
    }

    public bool Save()
    {
        if (!_readOnly)
        {
            _document["general"]!["theme"] = Theme.ToString();
            _document["hotkeys"] = JsonSerializer.SerializeToNode(Bindings, Json);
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
