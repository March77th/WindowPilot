using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowPilot.Core;
using WindowPilot.ViewModels;
using WindowPilot.Services;

namespace WindowPilot.Views;

public sealed partial class CenteringPage : Page
{
    private readonly Preferences _settings;
    private CenteringViewModel Model { get; }

    internal CenteringPage(Preferences settings, Action updateWarning, bool rules = false)
    {
        InitializeComponent();
        EnabledSwitch.Loaded += StateSwitch.AlignLeft;
        Filter.Loaded += StateSwitch.AlignLeft;
        _settings = settings;
        Model = new(settings, updateWarning, rules, EditEntryAsync);
        if (rules)
        {
            Options.Visibility = Mode.Visibility = Visibility.Collapsed;
            AddButton.Content = "添加规则";
            Empty.Text = "暂无窗口规则";
        }
        else
        {
            RuleLabel.Visibility = Visibility.Collapsed;
            ConfigureCentering();
        }
        Loaded += (_, _) =>
        {
            settings.EntriesChanged += Model.Refresh;
            Model.Refresh();
        };
        Unloaded += (_, _) => settings.EntriesChanged -= Model.Refresh;
    }

    private Task EditEntryAsync(WindowEntry? entry) => new RuleDialog(this, _settings, Model).ShowAsync(entry);

    private void ConfirmDelete(object sender, RoutedEventArgs args)
    {
        var button = (Button)sender;
        var message = Model.IsRuleEditor ? "确定要删除此规则吗？" : "确定要删除此项吗？";
        ConfirmFlyout.Show(button, message, "删除", Model.DeleteCommand, button.DataContext);
    }

    private void ConfigureCentering()
    {
        var options = _settings.Centering;
        EnabledSwitch.IsOn = options.Enabled;
        Filter.IsOn = options.FilterSmall;
        Threshold.Value = options.Threshold;
        Mode.SelectedIndex = options.UseWhitelist ? 1 : 0;
        var screens = WindowCatalog.Displays().Select(screen => screen.Device);
        var ids = new List<string> { "original", "primary", "cursor" };
        ids.AddRange(screens);
        var names = new List<string> { "窗口所在显示器", "主显示器", "鼠标所在显示器" };
        names.AddRange(screens.Select(id => id.Split('\\').Last()));
        if (!ids.Contains(_settings.Display))
        {
            ids.Add(_settings.Display);
            names.Add("指定显示器已断开（使用原屏）");
        }
        Displays.ItemsSource = names;
        Displays.SelectedIndex = ids.IndexOf(_settings.Display);
        Displays.SelectionChanged += (_, _) =>
        {
            var display = Model.Change(_settings.Display, ids[Displays.SelectedIndex], value => _settings.Display = value);
            Displays.SelectedIndex = ids.IndexOf(display);
        };
        EnabledSwitch.Toggled += (_, _) =>
        {
            EnabledSwitch.IsOn = Model.Change(options.Enabled, EnabledSwitch.IsOn, value => options.Enabled = value);
        };
        Filter.Toggled += (_, _) =>
        {
            Filter.IsOn = Model.Change(options.FilterSmall, Filter.IsOn, value => options.FilterSmall = value);
        };
        Threshold.ValueChanged += (_, e) =>
        {
            int threshold = double.IsNaN(e.NewValue) ? options.Threshold : (int)Math.Round(e.NewValue);
            Threshold.Value = Model.Change(options.Threshold, threshold, value => options.Threshold = value);
        };
        Mode.OnChoiceChanged(() =>
        {
            Mode.SelectedIndex = Model.Change(options.UseWhitelist, Mode.SelectedIndex == 1, value => options.UseWhitelist = value) ? 1 : 0;
            Model.SwitchMode();
        });
    }

    private ItemsControl? _dragList;
    private int _from, _to;

    private void StartDrag(object sender, PointerRoutedEventArgs args)
    {
        var handle = (Border)sender;
        if (args.GetCurrentPoint(handle).Properties.IsLeftButtonPressed && handle.CapturePointer(args.Pointer))
        {
            // 只在手柄所属的列表内定位，规则不能移到其他应用。
            DependencyObject parent = handle;
            while (parent is not ItemsControl) parent = VisualTreeHelper.GetParent(parent);
            _dragList = (ItemsControl)parent;
            _from = _to = _dragList.Items.IndexOf(handle.DataContext);
            args.Handled = true;
        }
    }

    private void MoveDrag(object sender, PointerRoutedEventArgs args)
    {
        if (_dragList is { } list)
        {
            double y = args.GetCurrentPoint(Entries).Position.Y;
            double line = 0;
            int index = 0;
            for (; index < list.Items.Count; index++)
            {
                var row = (FrameworkElement)list.ContainerFromIndex(index);
                line = row.TransformToVisual(Entries).TransformPoint(default).Y;
                if (y < line + row.ActualHeight / 2) break;
                line += row.ActualHeight;
            }
            _to = index > _from ? index - 1 : index;
            Insertion.Margin = new Thickness(list == Entries ? 0 : 48, line - 1, 0, 0);
            Insertion.Visibility = _from == _to ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void CancelDrag(object sender, PointerRoutedEventArgs args)
    {
        _dragList = null;
        Insertion.Visibility = Visibility.Collapsed;
    }

    private void EndDrag(object sender, PointerRoutedEventArgs args)
    {
        var list = _dragList;
        ((Border)sender).ReleasePointerCapture(args.Pointer);
        if (list != null && _from != _to)
        {
            Model.Reorder(list == Entries ? null : (WindowGroup)list.DataContext, _from, _to);
        }
    }

    private void OnSwitchLoaded(object sender, RoutedEventArgs args) => StateSwitch.AlignLeft(sender, args);

    private void ToggleRule(object sender, RoutedEventArgs args)
    {
        var toggle = (ToggleSwitch)sender;
        if (toggle.DataContext is WindowEntry { Rule: SizeRule rule } && toggle.IsOn != rule.Enabled)
            Model.Edit(_settings.Rules, rules => rules[rules.FindIndex(r => ReferenceEquals(r, rule))] = rule with { Enabled = toggle.IsOn });
    }
}

internal sealed class WindowGroup(string process, List<WindowEntry> rows)
{
    public string Process => process;
    public List<WindowEntry> Rows => rows;
    public bool Expanded { get; set; } = true;
    public FrameworkElement Header => WindowPicker.Identity(Rows[0].App, "");
    public string CountLabel => Rows[0].HasRule ? $"{Rows.Count} 条规则" : $"{Rows.Count} 个条目";
}

internal sealed class WindowEntry(CenteringViewModel model, WindowMatch app, SizeRule? rule = null)
{
    public CenteringViewModel Model => model;
    public WindowMatch App => app;
    public SizeRule? Rule => rule;
    public bool HasRule => Rule != null;
    public bool Enabled => Rule?.Enabled == true;
    public string Condition => App.Mode switch
    {
        TitleMode.Exact => $"标题等于「{App.Title}」",
        TitleMode.Contains => $"标题包含「{App.Title}」",
        _ => "不限标题"
    };
    public bool HasDetails => HasRule || App.Note.Length > 0;
    public string Details
    {
        get
        {
            string details = App.Note;
            if (Rule != null)
            {
                string size = Rule.Maximize ? "最大化" : $"{Rule.Width} × {Rule.Height}";
                details = App.Note.Length == 0 ? size : $"{size} · {App.Note}";
            }
            return details;
        }
    }
}
