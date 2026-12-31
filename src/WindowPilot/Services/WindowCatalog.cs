using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Drawing;
using WindowPilot.Core;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Storage;
using Windows.Storage.FileProperties;
using static Windows.Win32.PInvoke;

namespace WindowPilot.Services;

internal sealed record WindowTarget(HWND Handle, uint ProcessId, string Title, WindowMatch Match)
{
    // 列表打开后目标可能关闭，添加规则时沿用枚举时的尺寸。
    public System.Drawing.Size Size { get; } = WindowController.VisibleSize(Handle);

    public bool Exists => GetWindowThreadProcessId(Handle, out uint pid) != 0 && pid == ProcessId
        && WindowCatalog.ClassName(Handle) == Match.ClassName;
}

internal readonly record struct MonitorInfo(string Device, Rectangle Screen, Rectangle Work);

internal static class WindowCatalog
{
    internal static string Title(HWND hwnd)
    {
        var buffer = new char[GetWindowTextLength(hwnd) + 1];
        return new string(buffer, 0, GetWindowText(hwnd, buffer));
    }

    internal static string ClassName(HWND hwnd)
    {
        Span<char> name = stackalloc char[256];
        return new string(name[..GetClassName(hwnd, name)]);
    }

    internal static unsafe MonitorInfo Display(HMONITOR handle)
    {
        // 扩展结构的首字段是 MONITORINFO，cbSize 指定同时读取设备名。
        MONITORINFOEXW info = default;
        info.monitorInfo.cbSize = (uint)sizeof(MONITORINFOEXW);
        GetMonitorInfo(handle, ref info.monitorInfo);
        return new(info.szDevice.ToString(), info.monitorInfo.rcMonitor, info.monitorInfo.rcWork);
    }

    public static unsafe List<MonitorInfo> Displays()
    {
        List<MonitorInfo> devices = [];
        EnumDisplayMonitors(default, (RECT?)null, (handle, _, _, _) =>
        {
            devices.Add(Display(handle));
            return true;
        }, 0);
        return devices;
    }

    // 先枚举句柄，再读取程序元数据，避免在枚举回调内等待文件系统。
    public static async Task<List<WindowTarget>> ListAsync(HWND settingsWindow)
    {
        List<HWND> handles = [];
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if ((pid != Environment.ProcessId || hwnd == settingsWindow) && IsWindowVisible(hwnd) && WindowController.IsApplication(hwnd))
            {
                handles.Add(hwnd);
            }
            return true;
        }, 0);
        Dictionary<string, WindowMatch> cache = new(StringComparer.OrdinalIgnoreCase);
        List<WindowTarget> results = [];
        foreach (var hwnd in handles)
        {
            if (await ReadAsync(hwnd, cache, settingsWindow) is WindowTarget target)
            {
                results.Add(target);
            }
        }
        return results;
    }

    public static async Task<WindowTarget?> ReadAsync(HWND hwnd, Dictionary<string, WindowMatch>? cache = null, HWND settingsWindow = default)
    {
        GetWindowThreadProcessId(hwnd, out uint pid);
        WindowTarget? target = null;
        if ((pid != Environment.ProcessId || hwnd == settingsWindow) && WindowController.ProcessPath(pid) is string path)
        {
            string title = Title(hwnd);
            string className = ClassName(hwnd);
            if (cache == null || !cache.TryGetValue(path, out var app))
            {
                var process = Path.GetFileName(path);
                string? name = null;
                byte[]? icon = null;
                try
                {
                    name = FileVersionInfo.GetVersionInfo(path).FileDescription;
                    var file = await StorageFile.GetFileFromPathAsync(path);
                    using var thumbnail = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, 48, ThumbnailOptions.UseCurrentScale);
                    if (thumbnail != null)
                    {
                        using var stream = thumbnail.AsStreamForRead();
                        using var bytes = new MemoryStream();
                        await stream.CopyToAsync(bytes);
                        icon = bytes.ToArray();
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException)
                {
                    // 受保护程序可能只能读取进程名。
                }
                app = new(process, className, Name: string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(path) : name, Icon: icon);
                cache?.Add(path, app);
            }
            if (app.Process.Length > 0 && className.Length > 0)
                target = new WindowTarget(hwnd, pid, title, app with { ClassName = className });
        }
        return target;
    }
}
