using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using WindowPilot.Core;
using WindowPilot.Interop;
using static WindowPilot.Interop.NativeWindow;

namespace WindowPilot.Services;

internal sealed class WindowController(Preferences settings, TrayHost tray)
{
    private readonly record struct Frame(Rectangle Outer, Rectangle Visible)
    {
        public Point Center => new(Visible.X + Visible.Width / 2, Visible.Y + Visible.Height / 2);
    }

    private static Frame Measure(nint hwnd)
    {
        GetWindowRect(hwnd, out var outer);
        int hr = DwmGetWindowAttribute(hwnd, 9, out Rect visible, Marshal.SizeOf<Rect>());
        return new(outer.Bounds, hr == 0 ? visible.Bounds : outer.Bounds);
    }

    private static MonitorInfo MonitorAt(Point point)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfo(MonitorFromPoint(point, 2), ref info);
        return info;
    }

    private MonitorInfo Target(MonitorInfo original)
    {
        var target = original;
        if (settings.Display == "primary")
        {
            target = MonitorAt(Point.Empty);
        }
        else if (settings.Display == "cursor")
        {
            Shell.GetCursorPos(out var cursor);
            target = MonitorAt(new(cursor.X, cursor.Y));
        }
        else if (settings.Display != "original")
        {
            EnumDisplayMonitors(0, 0, (handle, _, _, _) =>
            {
                var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
                GetMonitorInfo(handle, ref info);
                if (info.Device == settings.Display)
                {
                    target = info;
                }
                return info.Device != settings.Display;
            }, 0);
        }
        return target;
    }

    private static bool Usable(nint hwnd, uint process, CancellationToken token)
    {
        Shell.GetWindowThreadProcessId(hwnd, out var current);
        return !token.IsCancellationRequested && current == process && IsWindowVisible(hwnd)
            && !IsIconic(hwnd) && !IsHungAppWindow(hwnd);
    }

    private static bool IsApplication(nint hwnd)
    {
        int style = GetWindowLongW(hwnd, -20);
        // 排除工具窗、无激活浮层、从属窗口和被系统隐藏的窗口。
        DwmGetWindowAttribute(hwnd, 14, out int cloaked, sizeof(int));
        return (style & 0x08000080) == 0 && cloaked == 0 && GetAncestor(hwnd, 2) == hwnd
            && (GetWindow(hwnd, 4) == 0 || (style & 0x40000) != 0) && GetWindowTextLength(hwnd) > 0;
    }

    private static bool FullScreen(Frame frame, MonitorInfo monitor) =>
        frame.Visible == monitor.Screen.Bounds;

    private static string? ProcessName(uint process)
    {
        using var handle = OpenProcess(0x1000, false, process);
        var path = new StringBuilder(1024);
        int length = path.Capacity;
        return !handle.IsInvalid && QueryFullProcessImageName(handle, 0, path, ref length)
            ? Path.GetFileName(path.ToString()) : null;
    }

    public async Task ApplyAsync(nint hwnd, uint process, CancellationToken token)
    {
        if (process != Environment.ProcessId && Usable(hwnd, process, token) && IsApplication(hwnd)
            && ProcessName(process) is string exe)
        {
            var name = new StringBuilder(256);
            GetClassName(hwnd, name, name.Capacity);
            string className = name.ToString();
            var rule = settings.Rules.FirstOrDefault(r => r.Enabled && r.Target.Matches(exe, className));
            var frame = Measure(hwnd);
            var original = MonitorAt(frame.Center);
            bool maximized = IsZoomed(hwnd);
            if (!maximized && !FullScreen(frame, original) && rule?.Maximize == true)
            {
                ShowWindowAsync(hwnd, 3); // SW_SHOWMAXIMIZED
            }
            else if (rule?.Maximize != true && (maximized ? rule != null : !FullScreen(frame, original)))
            {
                var options = settings.Centering;
                var list = options.UseWhitelist ? settings.Whitelist : settings.Blacklist;
                bool listed = list.Any(entry => entry.Matches(exe, className));
                Size expected = rule == null ? frame.Visible.Size : new(rule.Width, rule.Height);
                bool center = !tray.Paused && WindowLayout.ShouldCenter(options, listed, expected, original.Screen.Bounds.Size);
                if (center || rule != null)
                {
                    var target = center ? Target(original) : original;
                    if (maximized)
                    {
                        ShowWindowAsync(hwnd, 4); // SW_SHOWNOACTIVATE
                        await Task.Delay(100);
                    }
                    await Task.Run(() => Place(hwnd, process, target, center, rule, token));
                }
            }
        }
    }

    public Task<bool> CenterForegroundAsync()
    {
        var hwnd = GetForegroundWindow();
        Shell.GetWindowThreadProcessId(hwnd, out var process);
        var frame = Measure(hwnd);
        var monitor = MonitorAt(frame.Center);
        bool allowed = hwnd != 0 && !IsZoomed(hwnd) && !FullScreen(frame, monitor) && IsApplication(hwnd);
        return Task.Run(() => allowed && Place(hwnd, process, monitor, true, null, CancellationToken.None));
    }

    private static bool Place(nint hwnd, uint process, MonitorInfo target, bool center, SizeRule? rule, CancellationToken token)
    {
        bool success = false;
        var work = target.Work.Bounds;
        const uint flags = NoZOrder | NoActivate;
        if (work.Width > 0 && work.Height > 0 && Usable(hwnd, process, token) && !IsZoomed(hwnd))
        {
            var frame = Measure(hwnd);
            // 跨屏先触发 DPI 变化，再按新边框计算物理像素尺寸。
            bool crossed = MonitorAt(frame.Center).Device != target.Device;
            if (crossed)
            {
                SetWindowPos(hwnd, 0, work.X, work.Y, 0, 0, flags | NoSize);
                frame = Measure(hwnd);
            }
            bool reached = !crossed || MonitorAt(frame.Center).Device == target.Device;
            if (reached && rule != null && Usable(hwnd, process, token))
            {
                var size = WindowLayout.Limit(new(rule.Width, rule.Height), work);
                SetWindowPos(hwnd, 0, 0, 0, size.Width + frame.Outer.Width - frame.Visible.Width,
                    size.Height + frame.Outer.Height - frame.Visible.Height, flags | NoMove);
                frame = Measure(hwnd);
            }
            if (reached && Usable(hwnd, process, token))
            {
                var point = WindowLayout.Position(work, frame.Visible, center);
                int x = point.X + frame.Outer.X - frame.Visible.X;
                int y = point.Y + frame.Outer.Y - frame.Visible.Y;
                success = SetWindowPos(hwnd, 0, x, y, 0, 0, flags | NoSize)
                    && Measure(hwnd).Visible.Location == point;
            }
        }
        return success;
    }
}
