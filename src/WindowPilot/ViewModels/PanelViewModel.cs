using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;
using WindowPilot.Services;

namespace WindowPilot.ViewModels;

internal sealed partial class PanelViewModel(Preferences settings, Action updateWarning, Func<Preset?, Task<Preset?>> edit)
{
    public ObservableCollection<Preset> Presets { get; } = new(settings.Presets);

    public void SavePresets()
    {
        // 拖动先改变界面顺序，保存失败时再从配置恢复。
        if (!settings.EditList(settings.Presets, items =>
        {
            items.Clear();
            items.AddRange(Presets);
        }))
        {
            Presets.Clear();
            foreach (var item in settings.Presets) Presets.Add(item);
        }
        updateWarning();
    }

    // 覆盖导入允许同尺寸的独立条目。
    private int IndexOf(Preset preset) => settings.Presets.FindIndex(item => ReferenceEquals(item, preset));

    [RelayCommand]
    private void Delete(Preset preset)
    {
        Presets.RemoveAt(IndexOf(preset));
        SavePresets();
    }

    [RelayCommand]
    private async Task EditAsync(Preset? original)
    {
        if (await edit(original) is Preset value)
        {
            if (original == null) Presets.Add(value);
            else Presets[IndexOf(original)] = value;
            SavePresets();
        }
    }
}
