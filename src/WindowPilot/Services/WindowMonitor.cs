using System.ComponentModel;
using System.Runtime.InteropServices;
using WindowPilot.Interop;
using static WindowPilot.Interop.NativeWindow;

namespace WindowPilot.Services;

internal sealed class WindowMonitor : IDisposable
{
    private readonly WinEvent _callback;
    private readonly nint _objects;
    private readonly nint _moveStart;
    private readonly WindowController _controller;
    private readonly HashSet<nint> _created = [];
    private readonly Dictionary<nint, CancellationTokenSource> _pending = [];

    public event Action<nint>? Destroyed;

    public WindowMonitor(WindowController controller)
    {
        _controller = controller;
        _callback = OnEvent;
        // OUTOFCONTEXT | SKIPOWNPROCESS。只跟踪启动后新建的窗口。
        _objects = SetWinEventHook(Create, Hide, 0, _callback, 0, 0, 2);
        if (_objects == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        _moveStart = SetWinEventHook(10, 10, 0, _callback, 0, 0, 2);
        if (_moveStart == 0)
        {
            int error = Marshal.GetLastPInvokeError();
            UnhookWinEvent(_objects);
            throw new Win32Exception(error);
        }
    }

    private void OnEvent(nint hook, uint type, nint hwnd, int obj, int child, uint thread, uint time)
    {
        if (hwnd != 0 && obj == 0 && child == 0)
        {
            if (type == Show)
            {
                if (_created.Remove(hwnd))
                {
                    Shell.GetWindowThreadProcessId(hwnd, out var process);
                    var lifetime = new CancellationTokenSource();
                    _pending.Add(hwnd, lifetime);
                    _ = ApplyOnce(hwnd, process, lifetime);
                }
            }
            else
            {
                // 隐藏、销毁、句柄复用和用户开始拖动均使前一轮操作失效。
                _created.Remove(hwnd);
                if (_pending.Remove(hwnd, out var previous))
                {
                    previous.Cancel();
                }
                if (type == Destroy)
                {
                    Destroyed?.Invoke(hwnd);
                }
                else if (type == Create && GetAncestor(hwnd, 2) == hwnd)
                {
                    _created.Add(hwnd);
                }
            }
        }
    }

    private async Task ApplyOnce(nint hwnd, uint process, CancellationTokenSource lifetime)
    {
        // 让初始布局完成，耗时的跨进程操作不阻塞托盘消息循环。
        await Task.Delay(180);
        // 部分应用先显示空白窗口再设置标题。只等首次标题，不重试移动。
        for (int i = 0; i < 10 && !lifetime.IsCancellationRequested && GetWindowTextLength(hwnd) == 0; i++)
        {
            await Task.Delay(200);
        }
        if (!lifetime.IsCancellationRequested)
        {
            await _controller.ApplyAsync(hwnd, process, lifetime.Token);
            if (!lifetime.IsCancellationRequested)
            {
                _pending.Remove(hwnd);
            }
        }
        lifetime.Dispose();
    }

    public void Dispose()
    {
        UnhookWinEvent(_objects);
        UnhookWinEvent(_moveStart);
        foreach (var lifetime in _pending.Values)
        {
            lifetime.Cancel();
        }
        _pending.Clear();
    }
}
