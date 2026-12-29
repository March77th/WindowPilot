using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Globalization;
using WindowPilot.Core;
using WindowPilot.Services;
using WindowPilot.ViewModels;

namespace WindowPilot.Views;

internal sealed class RuleDialog(FrameworkElement owner, Preferences settings, CenteringViewModel model)
{
    public async Task ShowAsync(WindowEntry? entry)
    {
        if (entry == null)
        {
            var target = await WindowPicker.PickAsync(owner);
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
        if (model.IsRuleEditor)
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
        var dialog = AppDialog.Create(owner, model.IsRuleEditor ? "窗口尺寸规则" : "名单设置", content, "保存");
        AppDialog.ConfigureEditor(dialog, 400, model.IsRuleEditor ? 560 : 480);
        WindowMatch updated = app;
        dialog.SecondaryButtonClick += (_, args) =>
        {
            // 覆盖导入可能包含相同条目，编辑时定位原对象。
            updated = app with
            {
                Note = note.Text, Mode = (TitleMode)mode.SelectedIndex, Title = title.IsEnabled ? title.Text : ""
            };
            bool stale = target == null && (model.IsRuleEditor
                ? !settings.Rules.Exists(r => ReferenceEquals(r, rule))
                : !settings.ActiveList.Exists(m => ReferenceEquals(m, app)));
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
            else if ((target != null || !app.SameTarget(updated)) && model.ContainsTarget(updated))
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
                model.Edit(settings.Rules, rules =>
                {
                    if (rule == null) rules.Add(value);
                    else rules[rules.FindIndex(r => ReferenceEquals(r, rule))] = value;
                });
            }
            else
            {
                model.Edit(settings.ActiveList, list =>
                {
                    if (target != null) list.Add(updated);
                    else list[list.FindIndex(m => ReferenceEquals(m, app))] = updated;
                });
            }
        }
    }
}
