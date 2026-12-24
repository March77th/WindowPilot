using WindowPilot.Interop;
using Windows.System;

namespace WindowPilot.Services;

internal enum Shortcut { Center, Panel, Pause }

internal sealed class Hotkeys(nint hwnd, Preferences settings) : IDisposable
{
    // 高字节为 MOD_*，低字节为虚拟键码。相同组合复用注册 ID，允许批量交换。
    public static int[] Defaults => [0x1C0, 0x80D, 0];
    public static readonly string[] Labels = ["当前窗口居中", "快捷尺寸面板", "暂停或恢复自动居中"];
    private readonly HashSet<int> _registered = [];
    public string? Warning { get; private set; }
    public int[] Current { get; private set; } = new int[3];
    public event Action<Shortcut>? Pressed;
    public Action<int>? Recording { get; set; }

    public void Dispatch(int id)
    {
        int index = Array.IndexOf(Current, id);
        if (id != 0 && index >= 0)
        {
            if (Recording != null)
            {
                Recording(id);
            }
            else
            {
                Pressed?.Invoke((Shortcut)index);
            }
        }
    }

    public bool Apply(int[] requested, bool startup = false)
    {
        var next = (int[])requested.Clone();
        var conflicts = new List<string>();
        // 先申请新增组合，保存成功后才释放旧组合。
        for (int i = 0; i < next.Length; i++)
        {
            int key = next[i];
            if (key != 0 && !_registered.Contains(key))
            {
                if (Keyboard.RegisterHotKey(hwnd, key, (uint)(key >> 8) | 0x4000, (uint)(key & 255)))
                {
                    _registered.Add(key);
                }
                else
                {
                    next[i] = Current[i];
                    conflicts.Add($"{Labels[i]}（{Format(key)}）");
                }
            }
        }

        // 冲突回退可能使其它动作也无法换键，已有绑定优先。
        for (int i = 0; i < next.Length; i++)
        {
            int key = next[i];
            if (key != 0 && key != Current[i] && next.Where((_, j) => i != j).Contains(key))
            {
                conflicts.Add($"{Labels[i]}（{Format(key)}）");
                next[i] = Current[i];
                i = -1;
            }
        }

        Warning = conflicts.Count == 0 ? null : $"快捷键已占用或不可用：{string.Join("、", conflicts)}。请重新录制。";
        settings.Bindings = next;
        bool saved = settings.Save();
        if (saved || startup)
        {
            Current = next;
        }
        else
        {
            settings.Bindings = Current;
        }

        foreach (int key in _registered.Except(Current).ToArray())
        {
            Keyboard.UnregisterHotKey(hwnd, key);
            _registered.Remove(key);
        }
        return saved;
    }

    public static string Format(int chord)
    {
        var parts = new List<string>();
        if ((chord & 512) != 0) parts.Add("Ctrl");
        if ((chord & 256) != 0) parts.Add("Alt");
        if ((chord & 1024) != 0) parts.Add("Shift");
        if ((chord & 2048) != 0) parts.Add("Win");
        int key = chord & 255;
        parts.Add(key switch
        {
            0 => "未绑定",
            192 => "`",
            >= 48 and <= 57 => ((char)key).ToString(),
            _ => ((VirtualKey)key).ToString()
        });
        return string.Join(" + ", parts);
    }

    public void Dispose()
    {
        foreach (int key in _registered)
        {
            Keyboard.UnregisterHotKey(hwnd, key);
        }
    }
}
