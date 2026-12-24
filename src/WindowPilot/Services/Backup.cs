using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using WindowPilot.Core;

namespace WindowPilot.Services;

internal sealed partial class Preferences
{
    public async Task ExportFileAsync(string path)
    {
        if (string.Equals(Path.GetFullPath(path), Path.GetFullPath(_path), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("请将备份保存到当前配置文件以外的位置。");
        }
        string temp = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(temp, Export().ToJsonString(Json));
            File.Move(temp, path, true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    // 导出仅从白名单构造，避免泄露本机窗口状态、WebDAV 和登录凭据。
    public JsonObject Export() => JsonSerializer.SerializeToNode(new
    {
        schemaVersion = 1,
        general = new { theme = Theme.ToString() },
        Centering, Blacklist, Whitelist, Rules, Presets,
        panel = new { CenterAfterResize },
        hotkeys = Bindings,
        machine = new { AutoStart, Administrator, Display }
    }, Json)!.AsObject();

    public Preferences Preview(string json)
    {
        var source = JsonNode.Parse(json) as JsonObject ?? throw new JsonException();
        var data = Export();
        bool found = false;
        if (source["schemaVersion"]?.GetValue<int>() != 1) throw new JsonException();
        foreach (var (key, value) in source)
        {
            if (key != "schemaVersion" && data.ContainsKey(key))
            {
                if (value == null) throw new JsonException();
                if (data[key] is JsonObject group)
                {
                    foreach (var (name, field) in value.AsObject())
                    {
                        if (group.ContainsKey(name))
                        {
                            group[name] = field?.DeepClone() ?? throw new JsonException();
                            found = true;
                        }
                    }
                }
                else
                {
                    data[key] = value.DeepClone();
                    found = true;
                }
            }
        }
        if (!found) throw new JsonException();

        var candidate = new Preferences();
        candidate.Parse(data);
        foreach (var item in candidate.Blacklist.Concat(candidate.Whitelist).Concat(candidate.Rules.Select(r => r.Target)))
        {
            if (string.IsNullOrWhiteSpace(item.Process) || string.IsNullOrWhiteSpace(item.ClassName) ||
                item.Note == null || new StringInfo(item.Note).LengthInTextElements > 20)
            {
                throw new JsonException();
            }
        }
        return candidate;
    }

    private static List<T> Merge<T>(List<T> local, List<T> incoming, Func<T, WindowMatch> match)
    {
        var combined = new List<T>(local);
        foreach (var item in incoming)
        {
            var target = match(item);
            if (!combined.Any(entry => match(entry).Matches(target.Process, target.ClassName)))
            {
                combined.Add(item);
            }
        }
        return combined;
    }

    private void SetGroups(Preferences source)
    {
        Theme = source.Theme;
        Centering = source.Centering;
        Blacklist = source.Blacklist;
        Whitelist = source.Whitelist;
        Rules = source.Rules;
        Presets = source.Presets;
        CenterAfterResize = source.CenterAfterResize;
        Display = source.Display;
    }

    public async Task RestoreAsync(Preferences next, bool replace, bool machine, Hotkeys keys)
    {
        var previous = (Preferences)MemberwiseClone();
        next.Blacklist = Merge(replace ? [] : Blacklist, next.Blacklist, item => item);
        next.Whitelist = Merge(replace ? [] : Whitelist, next.Whitelist, item => item);
        next.Rules = Merge(replace ? [] : Rules, next.Rules, item => item.Target);
        next.Presets = replace ? next.Presets.Distinct().ToList() : Presets.Union(next.Presets).ToList();
        if (!machine) next.Display = Display;
        bool changeLogin = machine && (next.AutoStart != AutoStart || next.Administrator != Administrator);
        if (changeLogin && await ChangeLoginAsync(next.AutoStart, next.Administrator) is string error)
        {
            throw new InvalidOperationException(error);
        }

        SetGroups(next);
        if (keys.Apply(next.Bindings))
        {
            EntriesChanged?.Invoke();
            PresetsChanged?.Invoke();
        }
        else
        {
            SetGroups(previous);
            string message = Error!;
            if (changeLogin)
            {
                await LoginTask.ChangeAsync(previous.AutoStart, previous.Administrator);
                AutoStart = previous.AutoStart;
                Administrator = previous.Administrator;
                Save();
            }
            throw new IOException(message);
        }
    }
}
