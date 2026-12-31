using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using WindowPilot.Core;
using Windows.Win32;
using Windows.Win32.Foundation;
using WindowPilot.Services;
using WindowPilot.Views;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.System;

namespace WindowPilot;

public sealed partial class QuickPanel : UserControl, IDisposable
{
    private readonly Window _host;
    private readonly Action _close;
    private readonly Action<string, HWND, InfoBarSeverity> _notify;
    private readonly Preferences _settings;
    private WindowTarget _target = null!;
    private readonly SizeFields _fields;
    private CancellationTokenSource? _pending;

    internal QuickPanel(Window host, Preferences settings, Action close,
        Action<string, HWND, InfoBarSeverity> notify)
    {
        _host = host;
        _close = close;
        _notify = notify;
        InitializeComponent();
        _settings = settings;
        _fields = new SizeFields(0, 0, AddSteps);
        Input.Children.Add(_fields);
        RenderPresets();
        settings.PresetsChanged += RenderPresets;
        var presenter = (OverlappedPresenter)_host.AppWindow.Presenter;
        presenter.IsAlwaysOnTop = true;
        presenter.IsMinimizable = presenter.IsMaximizable = presenter.IsResizable = false;
        _host.AppWindow.IsShownInSwitchers = false;
    }

    public void Dispose()
    {
        _settings.PresetsChanged -= RenderPresets;
        Presets.Children.Clear();
    }

    internal void CancelPending()
    {
        _pending?.Cancel();
        _pending = null;
    }

    internal void ShowAtTarget(WindowTarget target)
    {
        var size = target.Size;
        if (_target == null || _target.Size != size || _target.Match.Process != target.Match.Process ||
            _target.Match.Name != target.Match.Name || !_target.Match.Icon.AsSpan().SequenceEqual(target.Match.Icon))
        {
            Identity.Content = WindowPicker.Identity(target.Match, $"当前尺寸　{size.Width} × {size.Height}");
        }
        _target = target;
        Process.Content = target.Match.Process;
        ClassName.Content = target.Match.ClassName;
        CopyHint.Text = "单击上方内容即可复制";
        Hint.Visibility = Visibility.Collapsed;
        _fields.WidthBox.Text = size.Width.ToString();
        _fields.HeightBox.Text = size.Height.ToString();
        Root.ChangeView(null, 0, null, true);
        var work = WindowController.WorkArea(_target.Handle);
        // 只有跨屏时才先移动宿主，以便按目标屏的 DPI 测量。
        if (work != WindowController.WorkArea((HWND)WinRT.Interop.WindowNative.GetWindowHandle(_host)))
            _host.AppWindow.Move(new PointInt32(work.X, work.Y));
        if (PanelContent.IsLoaded) SizeToContent();
        else PanelContent.Loaded += OnLoaded;
        _host.Activate();
        // 复用面板时也将焦点从上次编辑的输入框移回容器。
        PanelContent.Focus(FocusState.Programmatic);
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        PanelContent.Loaded -= OnLoaded;
        SizeToContent();
    }

    private void SizeToContent()
    {
        var work = WindowController.WorkArea(_target.Handle);
        double scale = PInvoke.GetDpiForWindow((HWND)WinRT.Interop.WindowNative.GetWindowHandle(_host)) / 96d;
        int width = Math.Min(work.Width, (int)(440 * scale));
        // 按内容实测高度加上标题栏和边框，避免固定估算值留下底部空白。
        var window = _host.AppWindow;
        int frameWidth = window.Size.Width - window.ClientSize.Width;
        int frameHeight = window.Size.Height - window.ClientSize.Height;
        PanelContent.Measure(new Windows.Foundation.Size((width - frameWidth) / scale, double.PositiveInfinity));
        double contentHeight = Caption.ActualHeight + PanelContent.DesiredSize.Height;
        const int maxPresetRows = 5;
        int rows = Presets.RowDefinitions.Count;
        if (PresetSection.Visibility == Visibility.Visible && rows > maxPresetRows)
        {
            double rowHeight = (Presets.DesiredSize.Height + Presets.RowSpacing) / rows;
            contentHeight -= (rows - maxPresetRows) * rowHeight;
        }
        // WinUI 在非整数缩放下可能将滚动视口向下取整，预留 1 个物理像素。
        int height = Math.Min(work.Height, frameHeight + (int)Math.Ceiling(contentHeight * scale) + 1);
        _host.AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - width) / 2,
            work.Y + (work.Height - height) / 2, width, height));
    }

    private void RenderPresets()
    {
        Presets.Children.Clear();
        PresetSection.Visibility = _settings.Presets.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var preset in _settings.Presets)
        {
            var button = new Button
            {
                Content = preset.ToString(),
                Padding = new Thickness(4, 5, 4, 6),
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            button.Click += async (_, _) => await ApplyAsync(preset);
            Presets.Children.Add(button);
        }
    }

    private FrameworkElement AddSteps(TextBox box)
    {
        // 标题覆盖整组控件，输入框与两侧按钮等高。
        var group = new StackPanel { Spacing = 8 };
        group.Children.Add(new TextBlock { Text = (string)box.Header });
        box.Header = null;
        var steps = new Grid { ColumnSpacing = 8 };
        steps.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        steps.ColumnDefinitions.Add(new ColumnDefinition());
        steps.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        foreach (int delta in new[] { -100, 100 })
        {
            var button = new Button
            {
                Content = delta > 0 ? "+" : "−",
                Width = 32,
                Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Stretch
            };
            button.Click += (_, _) =>
            {
                long current = SizeFields.Read(box);
                long value = current - current % 100;
                // 非整百时减号直接取下方整百，加号始终取下一档。
                if (delta > 0 || value == current)
                {
                    value += delta;
                }
                if (value is > 0 and <= int.MaxValue)
                {
                    box.Text = value.ToString();
                }
                else
                {
                    ShowHint("调整后的尺寸必须是正整数。");
                }
            };
            Grid.SetColumn(button, delta > 0 ? 2 : 0);
            steps.Children.Add(button);
        }
        Grid.SetColumn(box, 1);
        steps.Children.Add(box);
        group.Children.Add(steps);
        return group;
    }

    private void Copy(object sender, RoutedEventArgs args)
    {
        var data = new DataPackage();
        data.SetText((string)((Button)sender).Content);
        Clipboard.SetContent(data);
        CopyHint.Text = "已复制";
    }

    private void ShowHint(string message)
    {
        Hint.Text = message;
        Hint.Visibility = Visibility.Visible;
        // 提示会增加操作区高度，为下方的应用按钮留出空间。
        SizeToContent();
    }

    private void OnKey(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape)
        {
            args.Handled = true;
            _close();
        }
        else if (args.Key == VirtualKey.Enter)
        {
            args.Handled = true;
            Apply(this, args);
        }
    }

    private async void Apply(object sender, RoutedEventArgs args)
    {
        if (_fields.Valid)
        {
            await ApplyAsync(new(_fields.PixelWidth, _fields.PixelHeight), ReferenceEquals(sender, ApplyAndSave));
        }
        else
        {
            ShowHint("宽度和高度必须是正整数。");
        }
    }

    private async Task ApplyAsync(Preset preset, bool saveRule = false)
    {
        if (_pending == null)
        {
            // 关闭后即使立刻重开，旧操作也不能影响新目标。
            using var pending = new CancellationTokenSource();
            _pending = pending;
            var app = _target.Match;
            var rules = _settings.Rules;
            // 优先更新自动布局使用的规则，仅有禁用规则时保留其状态。
            SizeRule? FindRule() => _settings.FindRule(app.Process, app.ClassName, _target.Title, includeDisabled: true);
            var existing = saveRule ? FindRule() : null;
            bool confirmed = true;
            if (existing != null)
            {
                var dialog = AppDialog.Create(Root, "更新已有窗口规则？",
                    $"应用 {preset.Width} × {preset.Height} 并更新规则，保留原备注和启用状态。", "应用并更新");
                confirmed = await dialog.ShowAsync() == ContentDialogResult.Secondary;
            }

            if (confirmed && !pending.IsCancellationRequested)
            {
                // 先确认目标窗口接受了尺寸，再写入自动规则。
                bool success = await WindowController.ResizeAsync(_target, preset, _settings.CenterAfterResize, pending.Token);
                if (!pending.IsCancellationRequested)
                {
                    if (!_target.Exists)
                    {
                        _close();
                    }
                    else if (!success)
                    {
                        CloseWithNotice("未能调整到指定尺寸，请检查窗口限制或应用权限。", InfoBarSeverity.Warning);
                    }
                    else if (!saveRule)
                    {
                        _close();
                    }
                    else if (rules != _settings.Rules || !ReferenceEquals(existing, FindRule()))
                    {
                        CloseWithNotice("尺寸已应用，但规则已更改，请重新保存。", InfoBarSeverity.Warning);
                    }
                    else if (SaveRule(preset, existing))
                    {
                        CloseWithNotice("尺寸已应用并保存为窗口规则。", InfoBarSeverity.Success);
                    }
                    else
                    {
                        CloseWithNotice($"尺寸已应用，但规则未保存。{_settings.Error}", InfoBarSeverity.Warning);
                    }
                }
            }
            if (_pending == pending) _pending = null;
        }
    }

    private bool SaveRule(Preset preset, SizeRule? existing)
    {
        var rule = new SizeRule(existing?.Target ?? _target.Match, preset.Width, preset.Height, Enabled: existing?.Enabled ?? true);
        return _settings.EditList(_settings.Rules, items =>
        {
            if (existing == null) items.Add(rule);
            else items[items.FindIndex(item => ReferenceEquals(item, existing))] = rule;
        });
    }

    private void AddMatch(object sender, RoutedEventArgs args)
    {
        var app = _target.Match;
        var (list, name) = ReferenceEquals(sender, AddToWhitelist)
            ? (_settings.Whitelist, "白名单")
            : (_settings.Blacklist, "黑名单");
        if (list.Any(m => m.Matches(app.Process, app.ClassName, _target.Title)))
        {
            CloseWithNotice($"此类窗口已在{name}中。", InfoBarSeverity.Informational);
        }
        else if (_settings.EditList(list, items => items.Add(app)))
        {
            CloseWithNotice($"已加入{name}。", InfoBarSeverity.Success);
        }
        else
        {
            CloseWithNotice(_settings.Error!, InfoBarSeverity.Warning);
        }
    }

    private void CloseWithNotice(string message, InfoBarSeverity severity)
    {
        // 关闭面板后仍按原目标窗口所在屏显示结果。
        var target = _target.Handle;
        _close();
        _notify(message, target, severity);
    }
}
