using System.Text.Json;
using System.Text.Json.Nodes;
using WindowPilot.Core;

namespace WindowPilot.Services;

internal sealed partial class Preferences
{
    public async Task ExportFileAsync(string path)
    {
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
        schemaVersion = SchemaVersion,
        Centering, Blacklist, Whitelist, Rules, Presets,
        panel = new { CenterAfterResize },
        hotkeys = Bindings,
        machine = new { AutoStart, Display }
    }, Json)!.AsObject();

    public Preferences Preview(string json)
    {
        var data = JsonNode.Parse(json) as JsonObject ?? throw new JsonException();
        if (data["schemaVersion"]?.GetValue<int>() != SchemaVersion) throw new JsonException();

        var candidate = new Preferences();
        candidate.Parse(data, this);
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
        Centering = source.Centering;
        Blacklist = source.Blacklist;
        Whitelist = source.Whitelist;
        Rules = source.Rules;
        Presets = source.Presets;
        CenterAfterResize = source.CenterAfterResize;
        Display = source.Display;
    }

    public void Restore(Preferences next, bool replace, bool machine, Hotkeys keys)
    {
        var previous = (Preferences)MemberwiseClone();
        if (!replace)
        {
            next.Blacklist = Merge(Blacklist, next.Blacklist, item => item);
            next.Whitelist = Merge(Whitelist, next.Whitelist, item => item);
            next.Rules = Merge(Rules, next.Rules, item => item.Target);
            next.Presets = [.. Presets, .. next.Presets.Except(Presets)];
        }
        if (!machine) next.Display = Display;
        bool changeLogin = machine && next.AutoStart != AutoStart;
        if (changeLogin && ChangeLogin(next.AutoStart) is string error)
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
                try
                {
                    LoginTask.Change(previous.AutoStart);
                    AutoStart = previous.AutoStart;
                }
                catch (Exception ex) when (LoginTask.IsTaskError(ex))
                {
                    RefreshLogin();
                    message += $" 开机自启未能恢复：{LoginTask.Describe(ex)}";
                    message += LoginWarning ?? (AutoStart ? " 当前已开启。" : " 当前已关闭。");
                }
                if (!Save()) message += " 开机自启状态未能写回配置。";
            }
            throw new IOException(message);
        }
    }
}
