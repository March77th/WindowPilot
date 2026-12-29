using System.Drawing;

namespace WindowPilot.Core;

// 数值越大，匹配优先级越高。
public enum TitleMode { Any, Contains, Exact }

public sealed record WindowMatch(string Process, string ClassName, string Note = "", string Name = "", byte[]? Icon = null,
    TitleMode Mode = TitleMode.Any, string Title = "")
{
    public bool SameClass(string process, string className) =>
        string.Equals(Process, process, StringComparison.OrdinalIgnoreCase) && ClassName == className;

    public bool SameTarget(WindowMatch other) => SameClass(other.Process, other.ClassName)
        && Mode == other.Mode && string.Equals(Title, other.Title, StringComparison.OrdinalIgnoreCase);

    public bool Matches(string process, string className, string title) =>
        SameClass(process, className) && (Mode switch
        {
            TitleMode.Any => true,
            TitleMode.Contains => title.Contains(Title, StringComparison.OrdinalIgnoreCase),
            TitleMode.Exact => title.Equals(Title, StringComparison.OrdinalIgnoreCase),
            _ => false
        });
}

public sealed record SizeRule(WindowMatch Target, int Width, int Height, bool Maximize = false, bool Enabled = true);

public sealed class CenteringOptions
{
    public bool Enabled { get; set; } = true;
    public bool FilterSmall { get; set; } = true;
    public int Threshold { get; set; } = 10;
    public bool UseWhitelist { get; set; }
}

public static class WindowLayout
{
    public static bool ShouldCenter(CenteringOptions options, bool listed, Size expected, Size screen)
    {
        bool passes;
        if (options.UseWhitelist)
        {
            passes = listed;
        }
        else
        {
            // 使用原屏整屏面积，恰好等于阈值时仍允许居中。
            long area = (long)expected.Width * expected.Height;
            long full = (long)screen.Width * screen.Height;
            passes = !listed && (!options.FilterSmall || area * 100 >= full * options.Threshold);
        }
        return options.Enabled && passes;
    }

    public static Size Limit(Size size, Rectangle work) =>
        new(Math.Min(size.Width, work.Width), Math.Min(size.Height, work.Height));

    public static Point Position(Rectangle work, Rectangle visible, bool center)
    {
        Point point;
        if (center)
        {
            point = new(work.Left + Math.Max(0, work.Width - visible.Width) / 2,
                        work.Top + Math.Max(0, work.Height - visible.Height) / 2);
        }
        else
        {
            point = new(Math.Clamp(visible.Left, work.Left, work.Right - 1),
                        Math.Clamp(visible.Top, work.Top, work.Bottom - 1));
        }
        return point;
    }
}
