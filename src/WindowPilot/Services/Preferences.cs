using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;

namespace WindowPilot.Services;

internal sealed class Preferences
{
    private readonly string _path = Path.Combine(
        Environment.GetEnvironmentVariable("LOCALAPPDATA")!, "WindowPilot", "settings.json");
    private JsonObject _document = new() { ["schemaVersion"] = 1, ["general"] = new JsonObject() };
    private bool _readOnly;

    public bool FirstLaunch { get; private set; }
    public string? Error { get; private set; }
    public ElementTheme Theme { get; private set; } = ElementTheme.Light;
    public string Page { get; set; } = "General";

    public void Load()
    {
        FirstLaunch = !File.Exists(_path);
        if (FirstLaunch)
        {
            Save(Theme);
        }
        else
        {
            try
            {
                var data = JsonNode.Parse(File.ReadAllText(_path)) as JsonObject;
                if (data?["schemaVersion"]?.GetValue<int>() == 1 && data["general"] is JsonObject general
                    && Enum.TryParse<ElementTheme>(general["theme"]?.GetValue<string>(), out var theme)
                    && Enum.IsDefined(theme))
                {
                    _document = data;
                    Theme = theme;
                }
                else
                {
                    throw new JsonException();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
            {
                _readOnly = true;
                Error = "无法读取配置或版本不兼容。当前更改仅在本次运行期间生效，原文件已保留。";
            }
        }
    }

    public void Save(ElementTheme theme)
    {
        Theme = theme;
        if (!_readOnly)
        {
            // 仅更新已实现的设置，保留其他分组。
            _document["general"]!["theme"] = theme.ToString();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                File.WriteAllText(_path + ".tmp", _document.ToJsonString());
                File.Move(_path + ".tmp", _path, true);
                Error = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Error = "无法保存设置，请检查配置目录的写入权限。";
            }
        }
    }
}
