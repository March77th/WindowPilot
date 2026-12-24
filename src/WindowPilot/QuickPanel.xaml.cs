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

public sealed partial class QuickPanel : Window
{
    private readonly Preferences _settings;
    private readonly WindowTarget _target;
    private readonly SizeFields _fields;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _busy;

    internal QuickPanel(Preferences settings, WindowTarget target)
    {
        InitializeComponent();
        _settings = settings;
        _target = target;
        Root.RequestedTheme = settings.Theme;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        var size = WindowController.VisibleSize(target.Handle);
        Identity.Content = WindowPicker.Identity(target.Match, $"当前尺寸　{size.Width} × {size.Height}");
        Process.Content = target.Match.Process;
        ClassName.Content = target.Match.ClassName;
        _fields = new SizeFields(size.Width, size.Height);
        Input.Children.Add(_fields);
        AddSteps(_fields.WidthBox, 0);
        AddSteps(_fields.HeightBox, 1);
        RenderPresets();
        UpdateListLabel();
        settings.PresetsChanged += RenderPresets;
        Activated += OnActivated;
        Closed += OnClosed;
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args) => UpdateListLabel();

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _settings.PresetsChanged -= RenderPresets;
        Activated -= OnActivated;
        Closed -= OnClosed;
        _lifetime.Cancel();
        Presets.Children.Clear();
        SystemBackdrop = null;
        Content = null;
    }

    internal void ShowAtTarget()
    {
        var presenter = (OverlappedPresenter)AppWindow.Presenter;
        presenter.IsAlwaysOnTop = true;
        presenter.IsMinimizable = presenter.IsMaximizable = presenter.IsResizable = false;
        AppWindow.IsShownInSwitchers = false;
        var work = WindowController.WorkArea(_target.Handle);
        AppWindow.Move(new PointInt32(work.X, work.Y));
        double scale = Shell.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96d;
        int width = Math.Min(work.Width, (int)(430 * scale));
        int height = Math.Min(work.Height, (int)((322 + 40 * Math.Min(_settings.Presets.Count, 6)) * scale));
        AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - width) / 2,
            work.Y + (work.Height - height) / 2, width, height));
        Activate();
        _fields.WidthBox.Focus(FocusState.Programmatic);
        _fields.WidthBox.SelectAll();
    }

    private void UpdateListLabel() => AddToList.Content = _settings.Centering.UseWhitelist ? "加入白名单" : "加入黑名单";

    private void RenderPresets()
    {
        Presets.Children.Clear();
        foreach (var preset in _settings.Presets)
        {
            var button = new Button { Content = preset.ToString(), HorizontalAlignment = HorizontalAlignment.Stretch };
            button.Click += async (_, _) => await ApplyAsync(preset);
            Presets.Children.Add(button);
        }
    }

    private void AddSteps(TextBox box, int column)
    {
        if (column == 0)
        {
            _fields.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _fields.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _fields.RowSpacing = 6;
        }
        var steps = new Grid { ColumnSpacing = 6 };
        foreach (int delta in new[] { -100, 100 })
        {
            steps.ColumnDefinitions.Add(new ColumnDefinition());
            var button = new Button { Content = delta > 0 ? "+100" : "−100", HorizontalAlignment = HorizontalAlignment.Stretch };
            button.Click += (_, _) =>
            {
                long value = SizeFields.Read(box) + (long)delta;
                if (value is > 0 and <= int.MaxValue)
                {
                    box.Text = value.ToString();
                }
                else
                {
                    ShowHint("调整后的尺寸必须是正整数。");
                }
            };
            Grid.SetColumn(button, steps.Children.Count);
            steps.Children.Add(button);
        }
        Grid.SetRow(steps, 1);
        Grid.SetColumn(steps, column);
        _fields.Children.Add(steps);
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
            Close();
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
            await ApplyAsync(new(_fields.PixelWidth, _fields.PixelHeight));
        }
        else
        {
            ShowHint("宽度和高度必须是正整数。");
        }
    }

    private async Task ApplyAsync(Preset preset)
    {
        if (!_busy)
        {
            _busy = true;
            bool success = await WindowController.ResizeAsync(_target, preset, _settings.CenterAfterResize, _lifetime.Token);
            if (!_lifetime.IsCancellationRequested)
            {
                if (success || !_target.Exists)
                {
                    Close();
                }
                else
                {
                    ShowHint("未能调整到指定尺寸，请检查窗口限制或应用权限。");
                    _busy = false;
                }
            }
        }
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
            list.Add(app);
            ShowHint(_settings.SaveEntries() ? "已加入名单。" : _settings.Error!);
        }
    }

    private async void SaveRule(object sender, RoutedEventArgs args)
    {
        if (!_fields.Valid)
        {
            ShowHint("宽度和高度必须是正整数。");
        }
        else
        {
            var app = _target.Match;
            var rules = _settings.Rules;
            var existing = rules.FirstOrDefault(r => r.Target.Matches(app.Process, app.ClassName));
            var size = new SizeRule(app, _fields.PixelWidth, _fields.PixelHeight);
            bool save = existing == null;
            if (existing != null)
            {
                var dialog = new ContentDialog
                {
                    Title = "更新已有尺寸规则？", Content = $"改为 {size.Width} × {size.Height}，保留原备注和启用状态。",
                    PrimaryButtonText = "更新", CloseButtonText = "取消", RequestedTheme = Root.ActualTheme, XamlRoot = Root.XamlRoot
                };
                save = await dialog.ShowAsync() == ContentDialogResult.Primary;
            }
            if (save && _target.Exists)
            {
                if (existing != null && !rules.Contains(existing))
                {
                    ShowHint("规则已更改，请重新保存。");
                }
                else
                {
                    if (existing == null)
                    {
                        rules.Add(size);
                    }
                    else
                    {
                        rules[rules.IndexOf(existing)] = size with { Target = existing.Target, Enabled = existing.Enabled };
                    }
                    ShowHint(_settings.SaveEntries() ? "尺寸规则已保存。" : _settings.Error!);
                }
            }
        }
    }
}
