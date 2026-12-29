using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.System;

namespace WindowPilot.Services;

internal enum Shortcut { Center, Panel }

internal sealed class Hotkeys(HWND hwnd, Preferences settings) : IDisposable
{
    // 高字节为 MOD_*，低字节为虚拟键码。相同组合复用注册 ID，允许批量交换。
    public static int[] Defaults => [0x1C0, 0x131];
    public static readonly string[] Labels = ["当前窗口居中", "快捷尺寸面板"];
    private readonly int[] _active = new int[Labels.Length];
    public string? Warning { get; private set; }
    public int[] Current => settings.Bindings;
    public event Action<Shortcut>? Pressed;
    public Action<int>? Recording { get; set; }

    public void Dispatch(int id)
    {
        int index = Array.IndexOf(_active, id);
        if (id != 0 && index >= 0)
        {
            if (Recording != null) Recording(id);
            else Pressed?.Invoke((Shortcut)index);
        }
    }

    public void Assign(int index, int chord)
    {
        // 手动改绑时把组合键转给当前动作，两项一起保存。
        var next = Array.ConvertAll(Current, key => key == chord ? 0 : key);
        next[index] = chord;
        Apply(next);
    }

    public bool Apply(int[] requested)
    {
        var previous = settings.Bindings;
        settings.Bindings = requested;
        bool saved = settings.Save();
        if (saved) Register();
        else settings.Bindings = previous;
        return saved;
    }

    public void Register()
    {
        var requested = settings.Bindings;
        // 先释放已改动的组合，允许导入时交换按键，未改动的注册继续生效。
        for (int i = 0; i < _active.Length; i++)
        {
            if (_active[i] != 0 && _active[i] != requested[i])
            {
                PInvoke.UnregisterHotKey(hwnd, _active[i]);
                _active[i] = 0;
            }
        }

        // 只有本次注册成功的动作才能响应 WM_HOTKEY。
        var conflicts = new List<string>();
        for (int i = 0; i < requested.Length; i++)
        {
            int key = requested[i];
            if (key != 0 && _active[i] == 0)
            {
                var modifiers = (HOT_KEY_MODIFIERS)(key >> 8) | HOT_KEY_MODIFIERS.MOD_NOREPEAT;
                if (!_active.Contains(key) && PInvoke.RegisterHotKey(hwnd, key, modifiers, (uint)(key & 255)))
                    _active[i] = key;
                else
                    conflicts.Add($"{Labels[i]}（{Format(key)}）");
            }
        }
        Warning = conflicts.Count == 0 ? null : $"以下快捷键当前不可用，下次启动时会重试：{string.Join("、", conflicts)}。";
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
        foreach (int key in _active)
        {
            if (key != 0) PInvoke.UnregisterHotKey(hwnd, key);
        }
    }
}
