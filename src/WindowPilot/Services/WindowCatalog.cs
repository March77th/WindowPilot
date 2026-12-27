using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using WindowPilot.Core;
using WindowPilot.Interop;
using Windows.Storage;
using Windows.Storage.FileProperties;
using static WindowPilot.Interop.NativeWindow;

namespace WindowPilot.Services;

internal sealed record WindowTarget(nint Handle, uint ProcessId, string Title, WindowMatch Match)
{
    // 列表打开后目标可能关闭，添加规则时沿用枚举时的尺寸。
    public System.Drawing.Size Size { get; } = WindowController.VisibleSize(Handle);

    public bool Exists => Shell.GetWindowThreadProcessId(Handle, out uint pid) != 0 && pid == ProcessId
        && WindowCatalog.ClassName(Handle) == Match.ClassName;
}

internal static class WindowCatalog
{
    internal static string ClassName(nint hwnd)
    {
        var name = new StringBuilder(256);
        GetClassName(hwnd, name, name.Capacity);
        return name.ToString();
    }

    public static List<string> Displays()
    {
        List<string> devices = [];
        EnumDisplayMonitors(0, 0, (handle, _, _, _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            GetMonitorInfo(handle, ref info);
            devices.Add(info.Device);
            return true;
        }, 0);
        return devices;
    }

    // 先枚举句柄，再读取程序元数据，避免在枚举回调内等待文件系统。
    public static async Task<List<WindowTarget>> ListAsync()
    {
        List<nint> handles = [];
        EnumWindows((hwnd, _) =>
        {
            Shell.GetWindowThreadProcessId(hwnd, out var pid);
            if (pid != Environment.ProcessId && IsWindowVisible(hwnd) && WindowController.IsApplication(hwnd))
            {
                handles.Add(hwnd);
            }
            return true;
        }, 0);
        Dictionary<string, WindowMatch> cache = new(StringComparer.OrdinalIgnoreCase);
        List<WindowTarget> results = [];
        foreach (var hwnd in handles)
        {
            if (await ReadAsync(hwnd, cache) is WindowTarget target)
            {
                results.Add(target);
            }
        }
        return results;
    }

    public static async Task<WindowTarget?> ReadAsync(nint hwnd, Dictionary<string, WindowMatch>? cache = null)
    {
        Shell.GetWindowThreadProcessId(hwnd, out uint pid);
        WindowTarget? target = null;
        if (pid != Environment.ProcessId && WindowController.ProcessPath(pid) is string path)
        {
            var title = new StringBuilder(GetWindowTextLength(hwnd) + 1);
            GetWindowText(hwnd, title, title.Capacity);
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
                target = new WindowTarget(hwnd, pid, title.ToString(), app with { ClassName = className });
        }
        return target;
    }
}
