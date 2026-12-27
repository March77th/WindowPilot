using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using WindowPilot.Core;
using WindowPilot.Interop;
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
    private readonly Preferences _settings;
    private readonly WindowTarget _target;
    private readonly SizeFields _fields;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _busy;

    internal QuickPanel(Window host, Preferences settings, WindowTarget target, Action close)
    {
        _host = host;
        _close = close;
        InitializeComponent();
        _settings = settings;
        _target = target;
        var size = WindowController.VisibleSize(target.Handle);
        Identity.Content = WindowPicker.Identity(target.Match, $"当前尺寸　{size.Width} × {size.Height}");
        Process.Content = target.Match.Process;
        ClassName.Content = target.Match.ClassName;
        _fields = new SizeFields(size.Width, size.Height, AddSteps);
        Input.Children.Add(_fields);
        RenderPresets();
        UpdateListLabel();
        settings.PresetsChanged += RenderPresets;
        _host.Activated += OnActivated;
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args) => UpdateListLabel();

    public void Dispose()
    {
        _settings.PresetsChanged -= RenderPresets;
        _host.Activated -= OnActivated;
        _lifetime.Cancel();
        Presets.Children.Clear();
    }

    internal void ShowAtTarget()
    {
        var presenter = (OverlappedPresenter)_host.AppWindow.Presenter;
        presenter.IsAlwaysOnTop = true;
        presenter.IsMinimizable = presenter.IsMaximizable = presenter.IsResizable = false;
        _host.AppWindow.IsShownInSwitchers = false;
        var work = WindowController.WorkArea(_target.Handle);
        _host.AppWindow.Move(new PointInt32(work.X, work.Y));
        PanelContent.Loaded += SizeToContent;
        _host.Activate();
        _fields.WidthBox.Focus(FocusState.Programmatic);
        _fields.WidthBox.SelectAll();
    }

    private void SizeToContent(object sender, RoutedEventArgs args)
    {
        var work = WindowController.WorkArea(_target.Handle);
        double scale = Shell.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(_host)) / 96d;
        int width = Math.Min(work.Width, (int)(430 * scale));
        // 按内容实测高度加上标题栏和边框，避免固定估算值留下底部空白。
        var window = _host.AppWindow;
        int frameWidth = window.Size.Width - window.ClientSize.Width;
        int frameHeight = window.Size.Height - window.ClientSize.Height;
        PanelContent.Measure(new Windows.Foundation.Size((width - frameWidth) / scale, double.PositiveInfinity));
        double contentHeight = PanelContent.DesiredSize.Height;
        const int maxPresetRows = 5;
        int rows = Presets.RowDefinitions.Count;
        if (rows > maxPresetRows)
        {
            double rowHeight = (Presets.DesiredSize.Height + Presets.RowSpacing) / rows;
            contentHeight -= (rows - maxPresetRows) * rowHeight;
        }
        int height = Math.Min(work.Height, frameHeight + (int)Math.Ceiling(contentHeight * scale));
        _host.AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - width) / 2,
            work.Y + (work.Height - height) / 2, width, height));
    }

    private void UpdateListLabel() => AddToList.Content = _settings.Centering.UseWhitelist ? "加入白名单" : "加入黑名单";

    private void RenderPresets()
    {
        Presets.Children.Clear();
        Presets.RowDefinitions.Clear();
        PresetSection.Visibility = _settings.Presets.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var preset in _settings.Presets)
        {
            int column = Presets.Children.Count % Presets.ColumnDefinitions.Count;
            if (column == 0)
            {
                Presets.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }
            var button = new Button
            {
                Content = preset.ToString(),
                Padding = new Thickness(4, 5, 4, 6),
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            Grid.SetRow(button, Presets.RowDefinitions.Count - 1);
            Grid.SetColumn(button, column);
            button.Click += async (_, _) => await ApplyAsync(preset);
            Presets.Children.Add(button);
        }
    }

    private FrameworkElement AddSteps(TextBox box)
    {
        // 标题覆盖整组控件，输入框与两侧按钮等高。
        var group = new StackPanel { Spacing = 6 };
        group.Children.Add(new TextBlock { Text = (string)box.Header });
        box.Header = null;
        var steps = new Grid { ColumnSpacing = 6 };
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
        if (!_busy)
        {
            _busy = true;
            var app = _target.Match;
            var rules = _settings.Rules;
            SizeRule? FindRule() => rules.FirstOrDefault(r => r.Target.Matches(app.Process, app.ClassName));
            var existing = saveRule ? FindRule() : null;
            bool confirmed = true;
            if (existing != null)
            {
                var dialog = new ContentDialog
                {
                    Title = "更新已有尺寸规则？",
                    Content = $"应用 {preset.Width} × {preset.Height} 并更新规则，保留原备注和启用状态。",
                    PrimaryButtonText = "应用并更新", CloseButtonText = "取消",
                    RequestedTheme = Root.ActualTheme, XamlRoot = Root.XamlRoot
                };
                confirmed = await dialog.ShowAsync() == ContentDialogResult.Primary;
            }

            if (confirmed && !_lifetime.IsCancellationRequested)
            {
                // 先确认目标窗口接受了尺寸，再写入自动规则。
                bool success = await WindowController.ResizeAsync(_target, preset, _settings.CenterAfterResize, _lifetime.Token);
                if (!_lifetime.IsCancellationRequested)
                {
                    if (!_target.Exists)
                    {
                        _close();
                    }
                    else if (!success)
                    {
                        ShowHint("未能调整到指定尺寸，请检查窗口限制或应用权限。");
                    }
                    else if (saveRule && (rules != _settings.Rules || existing != FindRule()))
                    {
                        ShowHint("尺寸已应用，但规则已更改，请重新保存。");
                    }
                    else if (saveRule && !SaveRule(preset, existing))
                    {
                        ShowHint($"尺寸已应用，但规则未保存。{_settings.Error}");
                    }
                    else
                    {
                        _close();
                    }
                }
            }
            _busy = false;
        }
    }

    private bool SaveRule(Preset preset, SizeRule? existing)
    {
        var rule = new SizeRule(existing?.Target ?? _target.Match, preset.Width, preset.Height, Enabled: existing?.Enabled ?? true);
        return _settings.EditList(_settings.Rules, items =>
        {
            if (existing == null) items.Add(rule);
            else items[items.IndexOf(existing)] = rule;
        });
    }

    private void AddMatch(object sender, RoutedEventArgs args)
    {
        var app = _target.Match;
        var list = _settings.ActiveList;
        if (list.Any(m => m.Matches(app.Process, app.ClassName)))
        {
            ShowHint("此类窗口已在名单中。");
        }
        else
        {
            ShowHint(_settings.EditList(list, items => items.Add(app)) ? "已加入名单。" : _settings.Error!);
        }
    }
}
