using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Globalization;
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
    private readonly bool _rules;

    internal CenteringPage(Preferences settings, Action updateWarning, bool rules = false)
    {
        InitializeComponent();
        EnabledSwitch.Loaded += StateSwitch.AlignLeft;
        Filter.Loaded += StateSwitch.AlignLeft;
        _settings = settings;
        _rules = rules;
        Model = new(settings, updateWarning, rules, EditEntryAsync);
        if (rules)
        {
            Options.Visibility = Mode.Visibility = Visibility.Collapsed;
            AddButton.Content = "添加规则";
            Empty.Text = "暂无尺寸规则";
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

    private async Task EditEntryAsync(WindowEntry? entry)
    {
        if (entry == null)
        {
            var target = await WindowPicker.PickAsync(this);
            if (target != null) await EditAsync(target.Match, null, target);
        }
        else await EditAsync(entry.App, entry.Rule, null);
    }

    private async Task EditAsync(WindowMatch app, SizeRule? rule, WindowTarget? target)
    {
        var note = new TextBox { Text = app.Note };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(WindowPicker.Identity(app, $"进程名　{app.Process}\n窗口类名　{app.ClassName}"));
        var mode = new Segmented
        {
            ItemsSource = new[] { "不限制", "包含", "完全匹配" }, SelectedIndex = (int)app.Mode
        };
        var title = new TextBox { Text = target?.Title ?? app.Title, PlaceholderText = "请输入窗口标题" };
        void UpdateTitle() => title.IsEnabled = mode.SelectedIndex != (int)TitleMode.Any;
        UpdateTitle();
        mode.OnChoiceChanged(UpdateTitle);
        var titleHeader = AppDialog.ChoiceRow("窗口标题", mode);
        content.Children.Add(new StackPanel { Spacing = 8, Children = { titleHeader, title } });
        SizeFields? fields = null;
        Segmented? state = null;
        if (_rules)
        {
            var size = target?.Size ?? default;
            fields = new SizeFields(rule?.Width ?? size.Width, rule?.Height ?? size.Height);
            state = new Segmented
            {
                ItemsSource = new[] { "指定尺寸", "最大化" }, SelectedIndex = rule?.Maximize == true ? 1 : 0
            };
            content.Children.Add(AppDialog.ChoiceRow("窗口状态", state));
            content.Children.Add(fields);
            // 最大化时保留输入框的位置和原值。
            void UpdateFields() => fields.WidthBox.IsEnabled = fields.HeightBox.IsEnabled = state.SelectedIndex == 0;
            UpdateFields();
            state.OnChoiceChanged(UpdateFields);
        }

        // 文本区为计数留位，清除按钮由 WinUI 单独占列。
        note.Padding = new Thickness(10, 5, 54, 6);
        var count = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12, Opacity = 0.7, IsHitTestVisible = false
        };
        // 单行备注框仅在聚焦且有内容时显示清除按钮。
        void UpdateMargin() => count.Margin = new Thickness(0, 0,
            note.FocusState != FocusState.Unfocused && note.Text.Length > 0 ? 36 : 10, 0);
        UpdateMargin();
        note.GotFocus += (_, _) => UpdateMargin();
        note.LostFocus += (_, _) => UpdateMargin();
        note.TextChanged += (_, _) => UpdateMargin();
        const int limit = 20;
        int length = new StringInfo(note.Text).LengthInTextElements;
        count.Text = $"{length}/{limit}";
        note.BeforeTextChanging += (_, e) =>
        {
            int next = new StringInfo(e.NewText).LengthInTextElements;
            if (next > limit) e.Cancel = true;
            else
            {
                length = next;
                count.Text = $"{length}/{limit}";
            }
        };
        content.Children.Add(new StackPanel
        {
            Spacing = 8, Children = { new TextBlock { Text = "备注" }, new Grid { Children = { note, count } } }
        });
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        content.Children.Add(error);
        var dialog = AppDialog.Create(this, _rules ? "窗口尺寸规则" : "名单设置", content, "保存");
        AppDialog.ConfigureEditor(dialog, 400, _rules ? 560 : 480);
        WindowMatch updated = app;
        dialog.SecondaryButtonClick += (_, args) =>
        {
            // 覆盖导入可能包含相同条目，编辑时定位原对象。
            updated = app with
            {
                Note = note.Text, Mode = (TitleMode)mode.SelectedIndex, Title = title.IsEnabled ? title.Text : ""
            };
            bool stale = target == null && (_rules
                ? !_settings.Rules.Exists(r => ReferenceEquals(r, rule))
                : !_settings.ActiveList.Exists(m => ReferenceEquals(m, app)));
            if (stale)
            {
                error.Text = "条目已更改，请取消后重新编辑。";
                args.Cancel = true;
            }
            else if (title.IsEnabled && string.IsNullOrWhiteSpace(title.Text))
            {
                error.Text = "请输入窗口标题。";
                args.Cancel = true;
            }
            else if ((target != null || !app.SameTarget(updated)) && Model.ContainsTarget(updated))
            {
                error.Text = "相同的匹配条件已存在，请修改标题条件。";
                args.Cancel = true;
            }
            else if (length > limit)
            {
                error.Text = $"备注最多 {limit} 个字。";
                args.Cancel = true;
            }
            else if (fields != null && state?.SelectedIndex == 0 && !fields.Valid)
            {
                error.Text = "请输入正整数宽度和高度。";
                args.Cancel = true;
            }
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Secondary)
        {
            if (fields != null)
            {
                var value = new SizeRule(updated, fields.PixelWidth, fields.PixelHeight, state?.SelectedIndex == 1, rule?.Enabled ?? true);
                Model.Edit(_settings.Rules, rules =>
                {
                    if (rule == null) rules.Add(value);
                    else rules[rules.FindIndex(r => ReferenceEquals(r, rule))] = value;
                });
            }
            else
            {
                Model.Edit(_settings.ActiveList, list =>
                {
                    if (target != null) list.Add(updated);
                    else list[list.FindIndex(m => ReferenceEquals(m, app))] = updated;
                });
            }
        }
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
