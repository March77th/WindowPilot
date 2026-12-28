using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowPilot.Core;
using WindowPilot.Services;

namespace WindowPilot.Views;

public sealed partial class CenteringPage : Page
{
    private readonly Preferences _settings;
    private readonly Action _updateWarning;
    private readonly bool _rules;

    internal CenteringPage(Preferences settings, Action updateWarning, bool rules = false)
    {
        InitializeComponent();
        _settings = settings;
        _rules = rules;
        _updateWarning = updateWarning;
        if (rules)
        {
            Options.Visibility = Mode.Visibility = Visibility.Collapsed;
            AddButton.Content = "添加规则";
        }
        else
        {
            RuleLabel.Visibility = Visibility.Collapsed;
            ConfigureCentering();
        }
        Loaded += (_, _) =>
        {
            settings.EntriesChanged += RenderEntries;
            RenderEntries();
        };
        Unloaded += (_, _) => settings.EntriesChanged -= RenderEntries;
    }

    private void ConfigureCentering()
    {
        var options = _settings.Centering;
        EnabledSwitch.Loaded += StateSwitch.AlignLeft;
        Filter.Loaded += StateSwitch.AlignLeft;
        EnabledSwitch.IsOn = options.Enabled;
        Filter.IsOn = options.FilterSmall;
        Threshold.Value = options.Threshold;
        Threshold.IsEnabled = Filter.IsOn;
        Mode.SelectedIndex = options.UseWhitelist ? 1 : 0;
        var screens = WindowCatalog.Displays();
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
            var display = Change(_settings.Display, ids[Displays.SelectedIndex], value => _settings.Display = value);
            Displays.SelectedIndex = ids.IndexOf(display);
        };
        EnabledSwitch.Toggled += (_, _) =>
        {
            EnabledSwitch.IsOn = Change(options.Enabled, EnabledSwitch.IsOn, value => options.Enabled = value);
        };
        Filter.Toggled += (_, _) =>
        {
            Threshold.IsEnabled = Filter.IsOn = Change(options.FilterSmall, Filter.IsOn, value => options.FilterSmall = value);
        };
        Threshold.ValueChanged += (_, e) =>
        {
            int threshold = double.IsNaN(e.NewValue) ? options.Threshold : (int)Math.Round(e.NewValue);
            Threshold.Value = Change(options.Threshold, threshold, value => options.Threshold = value);
        };
        Mode.SelectionChanged += (_, _) =>
        {
            Mode.SelectedIndex = Change(options.UseWhitelist, Mode.SelectedIndex == 1, value => options.UseWhitelist = value) ? 1 : 0;
            RenderEntries();
        };
    }

    private T Change<T>(T previous, T value, Action<T> assign)
    {
        T result = _settings.Change(previous, value, assign);
        _updateWarning();
        return result;
    }

    private void Edit<T>(List<T> items, Action<List<T>> edit)
    {
        _settings.EditList(items, edit);
        _updateWarning();
    }

    private void RenderEntries()
    {
        Entries.Children.Clear();
        Message.Visibility = Visibility.Collapsed;
        if (_rules)
        {
            foreach (var rule in _settings.Rules)
            {
                AddRow(rule.Target, rule);
            }
        }
        else
        {
            foreach (var app in _settings.ActiveList)
            {
                AddRow(app, null);
            }
        }
        if (Entries.Children.Count == 0)
        {
            Entries.Children.Add(new TextBlock { Text = _rules ? "暂无尺寸规则" : "名单为空", Opacity = 0.7 });
        }
    }

    private void AddRow(WindowMatch app, SizeRule? rule)
    {
        var row = new Grid { Style = (Style)Application.Current.Resources["SettingsCard"] };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var edit = new Button { Content = "编辑" };
        var delete = new Button { Content = "删除" };
        string details = app.Note;
        if (rule != null)
        {
            string size = rule.Maximize ? "最大化" : $"{rule.Width} × {rule.Height}";
            details = string.IsNullOrEmpty(app.Note) ? size : $"{size} · {app.Note}";
            var toggle = new ToggleSwitch { IsOn = rule.Enabled, OnContent = "开", OffContent = "关" };
            toggle.Loaded += StateSwitch.AlignLeft;
            toggle.Toggled += (_, _) =>
            {
                Edit(_settings.Rules, rules => rules[rules.FindIndex(r => ReferenceEquals(r, rule))] = rule with { Enabled = toggle.IsOn });
            };
            actions.Children.Add(toggle);
        }
        edit.Click += async (_, _) => await EditAsync(app, rule, null);
        delete.Click += (_, _) =>
        {
            if (rule != null) Edit(_settings.Rules, rules => rules.RemoveAll(r => ReferenceEquals(r, rule)));
            else Edit(_settings.ActiveList, list => list.RemoveAll(m => ReferenceEquals(m, app)));
        };
        actions.Children.Add(edit);
        actions.Children.Add(delete);
        Grid.SetColumn(actions, 1);
        row.Children.Add(WindowPicker.Identity(app, details));
        row.Children.Add(actions);
        Entries.Children.Add(row);
    }

    private bool ContainsTarget(WindowMatch app) => _rules
        ? _settings.Rules.Any(r => r.Target.Matches(app.Process, app.ClassName))
        : _settings.ActiveList.Any(m => m.Matches(app.Process, app.ClassName));

    private async void Add(object sender, RoutedEventArgs args)
    {
        var target = await WindowPicker.PickAsync(this);
        if (target != null)
        {
            var app = target.Match;
            if (ContainsTarget(app))
            {
                Message.Text = "此类窗口已存在，请编辑原条目。";
                Message.Visibility = Visibility.Visible;
            }
            else
            {
                await EditAsync(app, null, target);
            }
        }
    }

    private async Task EditAsync(WindowMatch app, SizeRule? rule, WindowTarget? target)
    {
        var note = new TextBox { Text = app.Note };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(WindowPicker.Identity(app, $"进程名　{app.Process}\n窗口类名　{app.ClassName}"));
        var size = target?.Size ?? default;
        var fields = new SizeFields(rule?.Width ?? size.Width, rule?.Height ?? size.Height);
        var maximize = new CheckBox { Content = "最大化窗口", IsChecked = rule?.Maximize == true };
        if (_rules)
        {
            content.Children.Add(maximize);
            content.Children.Add(fields);
            // 最大化时保留输入框的位置和原值。
            void UpdateFields() => fields.WidthBox.IsEnabled = fields.HeightBox.IsEnabled = maximize.IsChecked != true;
            UpdateFields();
            maximize.Click += (_, _) => UpdateFields();

            // 给字数和文本框自带的清除按钮分别留出空间。
            note.Padding = new Thickness(10, 5, 54, 6);
            var count = new TextBlock
            {
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 36, 0), FontSize = 12, Opacity = 0.7, IsHitTestVisible = false
            };
            void UpdateCount() => count.Text = $"{new StringInfo(note.Text).LengthInTextElements}/20";
            UpdateCount();
            note.TextChanging += (_, _) => UpdateCount();
            note.BeforeTextChanging += (_, e) => e.Cancel = new StringInfo(e.NewText).LengthInTextElements > 20;
            content.Children.Add(new StackPanel
            {
                Spacing = 4, Children = { new TextBlock { Text = "备注" }, new Grid { Children = { note, count } } }
            });
        }
        else
        {
            note.Header = "备注（选填，最多 20 个字）";
            content.Children.Add(note);
        }
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        content.Children.Add(error);
        var dialog = AppDialog.Create(this, _rules ? "窗口尺寸规则" : "名单备注", content, "保存");
        if (_rules)
        {
            AppDialog.ConfigureSizeEditor(dialog, 400, 480);
        }
        dialog.SecondaryButtonClick += (_, args) =>
        {
            // 覆盖导入可能包含相同条目，编辑时定位原对象。
            bool stale = target != null
                ? ContainsTarget(app)
                : _rules && !_settings.Rules.Exists(r => ReferenceEquals(r, rule));
            if (stale)
            {
                error.Text = "条目已更改，请取消后重新编辑。";
                args.Cancel = true;
            }
            else if (new StringInfo(note.Text).LengthInTextElements > 20)
            {
                error.Text = "备注最多 20 个字。";
                args.Cancel = true;
            }
            else if (_rules && maximize.IsChecked != true && !fields.Valid)
            {
                error.Text = "请输入正整数宽度和高度。";
                args.Cancel = true;
            }
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Secondary)
        {
            var updated = app with { Note = note.Text };
            if (_rules)
            {
                var value = new SizeRule(updated, fields.PixelWidth, fields.PixelHeight, maximize.IsChecked == true, rule?.Enabled ?? true);
                Edit(_settings.Rules, rules =>
                {
                    if (rule == null) rules.Add(value);
                    else rules[rules.FindIndex(r => ReferenceEquals(r, rule))] = value;
                });
            }
            else
            {
                Edit(_settings.ActiveList, list =>
                {
                    if (target != null) list.Add(updated);
                    else list[list.FindIndex(m => ReferenceEquals(m, app))] = updated;
                });
            }
        }
    }
}
