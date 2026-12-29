using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WindowPilot.Services;

namespace WindowPilot.ViewModels;

internal sealed partial class HotkeysViewModel(Hotkeys hotkeys, Action updateWarning) : ObservableObject
{
    private int _recording = -1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Center), nameof(Panel))]
    public partial string Prompt { get; set; } = "";

    public bool IsRecording => _recording >= 0;
    public string Center => Label(Shortcut.Center);
    public string Panel => Label(Shortcut.Panel);

    private string Label(Shortcut action) =>
        _recording == (int)action ? Prompt : Hotkeys.Format(hotkeys.Current[(int)action]);

    public void Record(Shortcut action)
    {
        _recording = (int)action;
        Prompt = "请按组合键";
        hotkeys.Recording = Assign;
    }

    public void EndRecording()
    {
        _recording = -1;
        hotkeys.Recording = null;
        Prompt = "";
    }

    public void Assign(int chord)
    {
        hotkeys.Assign(_recording, chord);
        EndRecording();
        updateWarning();
    }

    [RelayCommand]
    private void Clear(string index)
    {
        hotkeys.Assign(int.Parse(index), 0);
        Refresh();
    }

    [RelayCommand]
    private void Reset()
    {
        hotkeys.Apply(Hotkeys.Defaults);
        Refresh();
    }

    private void Refresh()
    {
        OnPropertyChanged(nameof(Center));
        OnPropertyChanged(nameof(Panel));
        updateWarning();
    }
}
