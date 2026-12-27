using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using WindowPilot.Core;
using WindowPilot.Interop;
using static WindowPilot.Interop.NativeWindow;

namespace WindowPilot.Services;

internal sealed class WindowController(Preferences settings)
{
    private readonly record struct Frame(Rectangle Outer, Rectangle Visible)
    {
        public Point Center => new(Visible.X + Visible.Width / 2, Visible.Y + Visible.Height / 2);
    }

    internal static Size VisibleSize(nint hwnd) => Measure(hwnd).Visible.Size;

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

    internal static bool IsApplication(nint hwnd, bool manual = false)
    {
        int style = GetWindowLongW(hwnd, -20);
        // 手动操作允许活动工具窗和从属对话框，自动布局仍只处理独立应用窗口。
        DwmGetWindowAttribute(hwnd, 14, out int cloaked, sizeof(int));
        return (style & 0x08000000) == 0 && cloaked == 0 && GetAncestor(hwnd, 2) == hwnd
            && (manual || ((style & 0x80) == 0 && (GetWindow(hwnd, 4) == 0 || (style & 0x40000) != 0)))
            && WindowCatalog.ClassName(hwnd) is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "#32768" or "tooltips_class32");
    }

    private static bool FullScreen(Frame frame, MonitorInfo monitor) =>
        frame.Visible == monitor.Screen.Bounds;

    internal static string? ProcessPath(uint process)
    {
        using var handle = OpenProcess(0x1000, false, process);
        const int ErrorInsufficientBuffer = 122;
        var path = new StringBuilder(260);
        while (!handle.IsInvalid)
        {
            int length = path.Capacity;
            if (QueryFullProcessImageName(handle, 0, path, ref length)) return path.ToString();
            if (Marshal.GetLastPInvokeError() != ErrorInsufficientBuffer) break;
            path.Capacity *= 2;
        }
        return null;
    }

    // 首次显示后等窗口位置和大小连续稳定，给延迟标题留出时间。
    private async Task WaitForLayoutAsync(nint hwnd, uint process, CancellationToken token)
    {
        long deadline = Environment.TickCount64 + 1200;
        Rectangle previous = default;
        int stable = 0;
        do
        {
            await Task.Delay(60);
            if (!Usable(hwnd, process, token) || !IsApplication(hwnd) || !GetWindowRect(hwnd, out var rect)) break;
            stable = rect.Bounds == previous ? stable + 1 : 0;
            previous = rect.Bounds;
            if (stable >= 2 && (!settings.Centering.Enabled || GetWindowTextLength(hwnd) > 0)) break;
        }
        while (Environment.TickCount64 < deadline);
    }

    private static async Task RestoreAsync(nint hwnd, uint process, CancellationToken token)
    {
        if (Usable(hwnd, process, token) && IsZoomed(hwnd))
        {
            ShowWindowAsync(hwnd, 4); // SW_SHOWNOACTIVATE
            long deadline = Environment.TickCount64 + 1000;
            while (Usable(hwnd, process, token) && IsZoomed(hwnd) && Environment.TickCount64 < deadline)
                await Task.Delay(20);
        }
    }

    public async Task ApplyAsync(nint hwnd, uint process, CancellationToken token)
    {
        await WaitForLayoutAsync(hwnd, process, token);
        if (process != Environment.ProcessId && Usable(hwnd, process, token) && IsApplication(hwnd)
            && ProcessPath(process) is string path)
        {
            string exe = Path.GetFileName(path);
            string className = WindowCatalog.ClassName(hwnd);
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
                var list = settings.ActiveList;
                bool listed = list.Any(entry => entry.Matches(exe, className));
                Size expected = rule == null ? frame.Visible.Size : new(rule.Width, rule.Height);
                // 空标题可能是启动画面，明确指定的尺寸规则仍然生效。
                bool center = GetWindowTextLength(hwnd) > 0 && WindowLayout.ShouldCenter(options, listed, expected, original.Screen.Bounds.Size);
                if (center || rule != null)
                {
                    var target = center ? Target(original) : original;
                    if (maximized) await RestoreAsync(hwnd, process, token);
                    Size? size = rule == null ? null : WindowLayout.Limit(expected, target.Work.Bounds);
                    await Task.Run(() => Place(hwnd, process, target, center, size, token));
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
        bool allowed = hwnd != 0 && !IsZoomed(hwnd) && !FullScreen(frame, monitor) && IsApplication(hwnd, manual: true);
        return Task.Run(() => allowed && Place(hwnd, process, monitor, true, null, CancellationToken.None));
    }

    internal static Rectangle WorkArea(nint hwnd) => MonitorAt(Measure(hwnd).Center).Work.Bounds;

    public static async Task<bool> ResizeAsync(WindowTarget window, Preset preset, bool center, CancellationToken token)
    {
        var hwnd = window.Handle;
        var frame = Measure(hwnd);
        var monitor = MonitorAt(frame.Center);
        bool success = false;
        if (window.Exists && (IsZoomed(hwnd) || !FullScreen(frame, monitor)))
        {
            await RestoreAsync(hwnd, window.ProcessId, token);
            // 手动尺寸保留用户输入，允许右侧和下侧超出工作区。
            var size = new Size(preset.Width, preset.Height);
            success = await Task.Run(() => window.Exists && Place(hwnd, window.ProcessId, monitor, center, size, token));
        }
        return success;
    }

    private static bool Place(nint hwnd, uint process, MonitorInfo target, bool center, Size? requested, CancellationToken token)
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
            if (reached && requested is Size size && Usable(hwnd, process, token))
            {
                long width = (long)size.Width + frame.Outer.Width - frame.Visible.Width;
                long height = (long)size.Height + frame.Outer.Height - frame.Visible.Height;
                if (width <= int.MaxValue && height <= int.MaxValue)
                {
                    SetWindowPos(hwnd, 0, 0, 0, (int)width, (int)height, flags | NoMove);
                    frame = Measure(hwnd);
                }
                else
                {
                    reached = false;
                }
            }
            if (reached && Usable(hwnd, process, token))
            {
                var point = WindowLayout.Position(work, frame.Visible, center);
                int x = point.X + frame.Outer.X - frame.Visible.X;
                int y = point.Y + frame.Outer.Y - frame.Visible.Y;
                success = SetWindowPos(hwnd, 0, x, y, 0, 0, flags | NoSize)
                    && Measure(hwnd).Visible.Location == point && (requested == null || frame.Visible.Size == requested);
            }
        }
        return success;
    }
}
