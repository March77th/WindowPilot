using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WindowPilot.Core;
using WindowPilot.Services;
using WindowPilot.Views;

namespace WindowPilot.ViewModels;

internal sealed partial class CenteringViewModel(
    Preferences settings, Action updateWarning, bool rules, Func<WindowEntry?, Task> editEntry) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial List<WindowGroup> Groups { get; private set; } = [];

    public bool IsRuleEditor => rules;
    public bool IsEmpty => Groups.Count == 0;

    [RelayCommand]
    private Task EditEntryAsync(WindowEntry? entry) => editEntry(entry);

    [RelayCommand]
    private void Delete(WindowEntry entry)
    {
        if (entry.Rule != null) Edit(settings.Rules, rules => rules.RemoveAll(r => ReferenceEquals(r, entry.Rule)));
        else Edit(settings.ActiveList, list => list.RemoveAll(m => ReferenceEquals(m, entry.App)));
    }

    public bool ContainsTarget(WindowMatch app) => rules
        ? settings.Rules.Any(r => r.Target.SameTarget(app))
        : settings.ActiveList.Any(m => m.SameTarget(app));

    public T Change<T>(T previous, T value, Action<T> assign)
    {
        T result = settings.Change(previous, value, assign);
        updateWarning();
        return result;
    }

    public void Edit<T>(List<T> items, Action<List<T>> edit)
    {
        settings.EditList(items, edit);
        updateWarning();
    }

    public void Refresh() => LoadGroups(Groups);

    public void SwitchMode() => LoadGroups([]);

    private void LoadGroups(List<WindowGroup> previousGroups)
    {
        var rows = rules
            ? settings.Rules.Select(rule => new WindowEntry(this, rule.Target, rule))
            : settings.ActiveList.Select(app => new WindowEntry(this, app));
        // 新增条目自动展开所属组，其他操作保留折叠状态。
        var previous = previousGroups.ToDictionary(g => g.Process, StringComparer.OrdinalIgnoreCase);
        var groups = new List<WindowGroup>();
        foreach (var group in rows.GroupBy(row => row.App.Process, StringComparer.OrdinalIgnoreCase))
        {
            var item = new WindowGroup(group.Key, [.. group]);
            if (previous.TryGetValue(group.Key, out var old))
                item.Expanded = old.Expanded || item.Rows.Count > old.Rows.Count;
            groups.Add(item);
        }
        Groups = groups;
    }

    public void Reorder(WindowGroup? group, int from, int to)
    {
        void Move<T>(List<T> items)
        {
            var item = items[from];
            items.RemoveAt(from);
            items.Insert(to, item);
        }

        if (group == null) Move(Groups);
        else Move(group.Rows);

        // 按展示顺序写回原列表，同级规则仍按列表先后匹配。
        var rows = Groups.SelectMany(group => group.Rows);
        if (rules)
            Edit(settings.Rules, items => { items.Clear(); items.AddRange(rows.Select(row => row.Rule!)); });
        else
            Edit(settings.ActiveList, items => { items.Clear(); items.AddRange(rows.Select(row => row.App)); });
    }
}
