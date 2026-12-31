using System.Text.Json;
using System.Text.Json.Nodes;
using WindowPilot.Core;

namespace WindowPilot.Services;

internal sealed partial class Preferences
{
    private const int BackupVersion = 1;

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

    public JsonObject Export()
    {
        var backup = SharedSettings();
        backup.Insert(0, "windowPilotBackup", BackupVersion);
        return backup;
    }

    public Preferences Preview(string json)
    {
        var data = ReadDocument(json);
        if (data["windowPilotBackup"] is not JsonValue marker ||
            !marker.TryGetValue<int>(out var version) || version != BackupVersion)
            throw new JsonException();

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
            if (!combined.Any(entry => match(entry).SameTarget(target)))
            {
                combined.Add(item);
            }
        }
        return combined;
    }

    private void SetGroups(Preferences source)
    {
        Theme = source.Theme;
        Material = source.Material;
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
            if (Theme != previous.Theme) ThemeChanged?.Invoke();
            if (Material != previous.Material) MaterialChanged?.Invoke();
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
