using System.Drawing;
using System.Runtime.InteropServices;
using WindowPilot.Core;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.System.Threading;
using Windows.Win32.UI.WindowsAndMessaging;
using static Windows.Win32.PInvoke;
using static Windows.Win32.UI.WindowsAndMessaging.SET_WINDOW_POS_FLAGS;
using static Windows.Win32.UI.WindowsAndMessaging.WINDOW_EX_STYLE;

namespace WindowPilot.Services;

internal sealed class WindowController(Preferences settings)
{
    public bool HasAutomaticLayout => settings.Centering.Enabled || settings.Rules.Exists(rule => rule.Enabled);

    private readonly record struct Frame(Rectangle Outer, Rectangle Visible)
    {
        public Point Center => new(Visible.X + Visible.Width / 2, Visible.Y + Visible.Height / 2);
    }

    internal static Rectangle VisibleBounds(HWND hwnd) => Measure(hwnd).Visible;

    private static unsafe Frame Measure(HWND hwnd)
    {
        GetWindowRect(hwnd, out var outer);
        RECT visible;
        var hr = DwmGetWindowAttribute(hwnd, DWMWINDOWATTRIBUTE.DWMWA_EXTENDED_FRAME_BOUNDS, &visible, (uint)sizeof(RECT));
        return new(outer, hr.Succeeded ? visible : outer);
    }

    private static MonitorInfo MonitorAt(Point point) =>
        WindowCatalog.Display(MonitorFromPoint(point, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST));

    private MonitorInfo Target(MonitorInfo original)
    {
        var target = original;
        if (settings.Display == "primary")
        {
            target = MonitorAt(Point.Empty);
        }
        else if (settings.Display == "cursor")
        {
            GetCursorPos(out var cursor);
            target = MonitorAt(cursor);
        }
        else if (settings.Display != "original")
        {
            target = WindowCatalog.Displays().FirstOrDefault(screen => screen.Device == settings.Display, original);
        }
        return target;
    }

    private static bool Usable(HWND hwnd, uint process, CancellationToken token)
    {
        GetWindowThreadProcessId(hwnd, out var current);
        return !token.IsCancellationRequested && current == process && IsWindowVisible(hwnd)
            && !IsIconic(hwnd) && !IsHungAppWindow(hwnd);
    }

    internal static unsafe bool IsApplication(HWND hwnd, bool manual = false)
    {
        var style = (WINDOW_EX_STYLE)GetWindowLong(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        // 手动操作允许活动工具窗和从属对话框，自动布局仍只处理独立应用窗口。
        int cloaked = 0;
        DwmGetWindowAttribute(hwnd, DWMWINDOWATTRIBUTE.DWMWA_CLOAKED, &cloaked, sizeof(int));
        return (style & WS_EX_NOACTIVATE) == 0 && cloaked == 0 && GetAncestor(hwnd, GET_ANCESTOR_FLAGS.GA_ROOT) == hwnd
            && (manual || ((style & WS_EX_TOOLWINDOW) == 0
                && (GetWindow(hwnd, GET_WINDOW_CMD.GW_OWNER).IsNull || (style & WS_EX_APPWINDOW) != 0)))
            && WindowCatalog.ClassName(hwnd) is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "#32768" or "tooltips_class32");
    }

    private static bool FullScreen(Frame frame, MonitorInfo monitor) =>
        frame.Visible == monitor.Screen;

    internal static string? ProcessPath(uint process)
    {
        using var handle = OpenProcess_SafeHandle(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, process);
        const int ErrorInsufficientBuffer = 122;
        var path = new char[260];
        while (!handle.IsInvalid)
        {
            uint length = (uint)path.Length;
            if (QueryFullProcessImageName(handle, 0, path, ref length)) return new string(path, 0, (int)length);
            if (Marshal.GetLastPInvokeError() != ErrorInsufficientBuffer) break;
            path = new char[path.Length * 2];
        }
        return null;
    }

    private (SizeRule? Rule, bool Listed) MatchWindow(HWND hwnd, string path, string title)
    {
        string exe = Path.GetFileName(path);
        string className = WindowCatalog.ClassName(hwnd);
        var rule = settings.FindRule(exe, className, title);
        return (rule, settings.ActiveList.Any(entry => entry.Matches(exe, className, title)));
    }

    // 标题规则可能覆盖通用最大化规则，关闭居中时也需等待标题。
    private async Task WaitForLayoutAsync(HWND hwnd, uint process, CancellationToken token)
    {
        long deadline = Environment.TickCount64 + 1200;
        Rectangle previous = default;
        int stable = 0;
        do
        {
            await Task.Delay(60);
            if (!Usable(hwnd, process, token) || !IsApplication(hwnd) || !GetWindowRect(hwnd, out var rect)) break;
            stable = (Rectangle)rect == previous ? stable + 1 : 0;
            previous = rect;
            if (stable < 2) continue;
            if (GetWindowTextLength(hwnd) > 0) break;
            if (stable == 2 && ProcessPath(process) is string path)
            {
                string exe = Path.GetFileName(path);
                string className = WindowCatalog.ClassName(hwnd);
                bool NeedsTitle(WindowMatch m) => m.Mode != TitleMode.Any && m.SameClass(exe, className);
                if (settings.Rules.Any(r => r.Enabled && NeedsTitle(r.Target))) continue;
                var (rule, listed) = MatchWindow(hwnd, path, "");
                if (!settings.Centering.Enabled || rule?.Maximize == true) break;
                if (listed != settings.Centering.UseWhitelist && !settings.ActiveList.Any(NeedsTitle)) break;
            }
        }
        while (Environment.TickCount64 < deadline);
    }

    private static async Task RestoreAsync(HWND hwnd, uint process, CancellationToken token)
    {
        if (Usable(hwnd, process, token) && IsZoomed(hwnd))
        {
            ShowWindowAsync(hwnd, SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE);
            long deadline = Environment.TickCount64 + 1000;
            while (Usable(hwnd, process, token) && IsZoomed(hwnd) && Environment.TickCount64 < deadline)
                await Task.Delay(20);
        }
    }

    public async Task ApplyAsync(HWND hwnd, uint process, CancellationToken token)
    {
        await WaitForLayoutAsync(hwnd, process, token);
        if (process != Environment.ProcessId && Usable(hwnd, process, token) && IsApplication(hwnd)
            && ProcessPath(process) is string path)
        {
            string title = WindowCatalog.Title(hwnd);
            var (rule, listed) = MatchWindow(hwnd, path, title);
            var frame = Measure(hwnd);
            var original = MonitorAt(frame.Center);
            bool maximized = IsZoomed(hwnd);
            if (!maximized && !FullScreen(frame, original) && rule?.Maximize == true)
            {
                ShowWindowAsync(hwnd, SHOW_WINDOW_CMD.SW_SHOWMAXIMIZED);
            }
            else if (rule?.Maximize != true && (maximized ? rule != null : !FullScreen(frame, original)))
            {
                var (target, center, size) = Placement(frame, original, rule, listed, title);
                if (center || size != null)
                {
                    if (maximized) await RestoreAsync(hwnd, process, token);
                    await Task.Run(() => Place(hwnd, process, target, center, size, token));
                }
            }
        }
    }

    private (MonitorInfo Target, bool Center, Size? Size) Placement(Frame frame, MonitorInfo original,
        SizeRule? rule, bool listed, string title)
    {
        Size expected = rule == null ? frame.Visible.Size : new(rule.Width, rule.Height);
        // 空标题可能是启动画面，明确指定的窗口规则仍然生效。
        bool center = title.Length > 0 && WindowLayout.ShouldCenter(settings.Centering, listed, expected, original.Screen.Size);
        var target = center ? Target(original) : original;
        return (target, center, rule == null ? null : WindowLayout.Limit(expected, target.Work));
    }

    private void RestoreBounds(HWND hwnd)
    {
        var saved = settings.Bounds;
        // 主屏原点为 (0, 0)，已有位置按可见左上角选择最近屏。
        var origin = saved == null ? Point.Empty : new Point(saved.X, saved.Y);
        var monitor = MonitorFromPoint(origin, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        var target = WindowCatalog.Display(monitor);
        var work = target.Work;
        GetDpiForMonitor(monitor, 0, out uint dpi, out _).ThrowOnFailure();
        double scale = dpi / 96d;
        int width = (int)Math.Min(Math.Round((saved?.WidthDip ?? 1200) * scale), work.Width);
        int height = (int)Math.Min(Math.Round((saved?.HeightDip ?? 800) * scale), work.Height);
        Point? position = saved == null ? null : new Point(
            Math.Clamp(saved.X, work.Left, work.Right - width),
            Math.Clamp(saved.Y, work.Top, work.Bottom - height));
        Place(hwnd, (uint)Environment.ProcessId, target, saved == null, new Size(width, height), CancellationToken.None, position);
    }

    internal void ApplySettings(HWND hwnd, Microsoft.UI.Windowing.OverlappedPresenter presenter)
    {
        RestoreBounds(hwnd);
        string title = WindowCatalog.Title(hwnd);
        var (rule, listed) = MatchWindow(hwnd, Environment.ProcessPath!, title);
        if (rule?.Maximize == true)
        {
            presenter.Maximize();
        }
        else
        {
            var frame = Measure(hwnd);
            var (target, center, size) = Placement(frame, MonitorAt(frame.Center), rule, listed, title);
            if (center || size != null)
                Place(hwnd, (uint)Environment.ProcessId, target, center, size, CancellationToken.None);
        }
    }

    public static Task<bool> CenterAsync(HWND hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var process);
        var frame = Measure(hwnd);
        var monitor = MonitorAt(frame.Center);
        bool allowed = !hwnd.IsNull && !IsZoomed(hwnd) && !FullScreen(frame, monitor) && IsApplication(hwnd, manual: true);
        return Task.Run(() => allowed && Place(hwnd, process, monitor, true, null, CancellationToken.None));
    }

    internal static Rectangle WorkArea(HWND hwnd) => MonitorAt(Measure(hwnd).Center).Work;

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

    private static bool Place(HWND hwnd, uint process, MonitorInfo target, bool center, Size? requested, CancellationToken token,
        Point? position = null)
    {
        bool success = false;
        var work = target.Work;
        const SET_WINDOW_POS_FLAGS flags = SWP_NOZORDER | SWP_NOACTIVATE;
        if (work.Width > 0 && work.Height > 0 && Usable(hwnd, process, token) && !IsZoomed(hwnd))
        {
            var frame = Measure(hwnd);
            // 跨屏先触发 DPI 变化，再按新边框计算物理像素尺寸。
            bool crossed = MonitorAt(frame.Center).Device != target.Device;
            if (crossed)
            {
                SetWindowPos(hwnd, default, work.X, work.Y, 0, 0, flags | SWP_NOSIZE);
                frame = Measure(hwnd);
            }
            bool reached = !crossed || MonitorAt(frame.Center).Device == target.Device;
            if (reached && requested is Size size && Usable(hwnd, process, token))
            {
                long width = (long)size.Width + frame.Outer.Width - frame.Visible.Width;
                long height = (long)size.Height + frame.Outer.Height - frame.Visible.Height;
                if (width <= int.MaxValue && height <= int.MaxValue)
                {
                    SetWindowPos(hwnd, default, 0, 0, (int)width, (int)height, flags | SWP_NOMOVE);
                    frame = Measure(hwnd);
                }
                else
                {
                    reached = false;
                }
            }
            if (reached && Usable(hwnd, process, token))
            {
                var point = position ?? WindowLayout.Position(work, frame.Visible, center);
                int x = point.X + frame.Outer.X - frame.Visible.X;
                int y = point.Y + frame.Outer.Y - frame.Visible.Y;
                success = SetWindowPos(hwnd, default, x, y, 0, 0, flags | SWP_NOSIZE)
                    && Measure(hwnd).Visible.Location == point && (requested == null || frame.Visible.Size == requested);
            }
        }
        return success;
    }
}
