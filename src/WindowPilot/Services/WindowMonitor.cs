using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.WindowsAndMessaging;
using static Windows.Win32.PInvoke;

namespace WindowPilot.Services;

internal sealed class WindowMonitor : IDisposable
{
    private readonly WINEVENTPROC _callback;
    private readonly HWINEVENTHOOK _objects;
    private readonly HWINEVENTHOOK _moveStart;
    private readonly WindowController _controller;
    private readonly HashSet<HWND> _created = [];
    private readonly Dictionary<HWND, CancellationTokenSource> _pending = [];

    public event Action<HWND>? Destroyed;

    public WindowMonitor(WindowController controller)
    {
        _controller = controller;
        _callback = OnEvent;
        // 只跟踪启动后新建的外部窗口。
        _objects = SetWinEventHook(EVENT_OBJECT_CREATE, EVENT_OBJECT_HIDE, default(HMODULE),
            _callback, 0, 0, WINEVENT_SKIPOWNPROCESS);
        if (_objects.IsNull)
        {
            throw new InvalidOperationException("无法监听窗口创建和显示事件。");
        }
        _moveStart = SetWinEventHook(EVENT_SYSTEM_MOVESIZESTART, EVENT_SYSTEM_MOVESIZESTART, default(HMODULE),
            _callback, 0, 0, WINEVENT_SKIPOWNPROCESS);
        if (_moveStart.IsNull)
        {
            UnhookWinEvent(_objects);
            throw new InvalidOperationException("无法监听窗口移动和调整大小事件。");
        }
    }

    private void OnEvent(HWINEVENTHOOK hook, uint type, HWND hwnd, int obj, int child, uint thread, uint time)
    {
        if (!hwnd.IsNull && obj == 0 && child == 0)
        {
            if (type == EVENT_OBJECT_SHOW)
            {
                if (_created.Remove(hwnd) && _controller.HasAutomaticLayout)
                {
                    GetWindowThreadProcessId(hwnd, out var process);
                    var lifetime = new CancellationTokenSource();
                    _pending.Add(hwnd, lifetime);
                    _ = ApplyOnce(hwnd, process, lifetime);
                }
            }
            else
            {
                // 隐藏、销毁、句柄复用和用户开始拖动均使前一轮操作失效。
                CancelPending(hwnd);
                if (type == EVENT_OBJECT_DESTROY)
                {
                    Destroyed?.Invoke(hwnd);
                }
                else if (type == EVENT_OBJECT_CREATE && GetAncestor(hwnd, GET_ANCESTOR_FLAGS.GA_ROOT) == hwnd)
                {
                    _created.Add(hwnd);
                }
            }
        }
    }

    public void CancelPending(HWND hwnd)
    {
        _created.Remove(hwnd);
        if (_pending.Remove(hwnd, out var previous)) previous.Cancel();
    }

    private async Task ApplyOnce(HWND hwnd, uint process, CancellationTokenSource lifetime)
    {
        await _controller.ApplyAsync(hwnd, process, lifetime.Token);
        if (!lifetime.IsCancellationRequested) _pending.Remove(hwnd);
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
