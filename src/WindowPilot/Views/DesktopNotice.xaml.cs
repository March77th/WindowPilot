using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;
using static Windows.Win32.PInvoke;
using static Windows.Win32.UI.WindowsAndMessaging.WINDOW_EX_STYLE;

namespace WindowPilot.Views;

public sealed partial class DesktopNotice : Window
{
    private readonly DispatcherTimer _fade = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private int _opacity;
    private readonly HWND _hwnd;
    private Windows.Graphics.RectInt32 _area;

    public DesktopNotice()
    {
        InitializeComponent();
        Bar.Loaded += (_, _) => Position();
        var presenter = (OverlappedPresenter)AppWindow.Presenter;
        presenter.IsResizable = presenter.IsMinimizable = presenter.IsMaximizable = false;
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsAlwaysOnTop = true;
        AppWindow.IsShownInSwitchers = false;

        // 分层窗口配合透明输入样式，让鼠标操作落到下方应用。
        _hwnd = (HWND)WinRT.Interop.WindowNative.GetWindowHandle(this);
        var style = (WINDOW_EX_STYLE)GetWindowLong(_hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        SetWindowLong(_hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (int)(style | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_LAYERED));
        _fade.Tick += (_, _) =>
        {
            _opacity = Math.Clamp(_opacity + (Bar.IsOpen ? 32 : -32), 0, 255);
            SetLayeredWindowAttributes(_hwnd, default, (byte)_opacity, LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_ALPHA);
            if (_opacity is 0 or 255) _fade.Stop();
            if (_opacity == 0) AppWindow.Hide();
        };
        // 替换消息时 Toolkit 会先关闭旧消息，避免此时隐藏窗口。
        Bar.Closed += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (!Bar.IsOpen) _fade.Start();
        });
    }

    internal void Show(string message, HWND target, InfoBarSeverity severity)
    {
        var display = target.IsNull ? DisplayArea.Primary :
            DisplayArea.GetFromWindowId(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(target), DisplayAreaFallback.Primary);
        // 首次加载及跨屏时先取得目标屏幕的 DPI。
        var area = display.WorkArea;
        if (_area.X != area.X || _area.Y != area.Y || !Bar.IsLoaded)
            AppWindow.MoveAndResize(new(area.X, area.Y, 1, 1));
        _area = area;
        Bar.Show(message, severity);
        if (Bar.IsLoaded) Position();
        SetLayeredWindowAttributes(_hwnd, default, (byte)_opacity, LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_ALPHA);
        AppWindow.Show(false);
        _fade.Start();
    }

    private void Position()
    {
        var area = _area;
        double scale = GetDpiForWindow(_hwnd) / 96d;
        // 按实际可用宽度测量换行高度，避免缩放取整后裁掉末行。
        Bar.Measure(new(420, double.PositiveInfinity));
        int width = Math.Min(area.Width, (int)Math.Ceiling((Bar.DesiredSize.Width + 4) * scale));
        Bar.Measure(new(width / scale, double.PositiveInfinity));
        int height = (int)Math.Ceiling(Bar.DesiredSize.Height * scale);
        AppWindow.MoveAndResize(new(area.X + (area.Width - width) / 2,
            area.Y + area.Height - height - (int)(12 * scale), width, height));
        int radius = (int)(24 * scale);
        SetWindowRgn(_hwnd, CreateRoundRectRgn(0, 0, width + 1, height + 1, radius, radius), true);
    }
}
