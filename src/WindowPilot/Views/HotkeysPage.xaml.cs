using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Win32;
using WindowPilot.Services;
using Windows.System;

namespace WindowPilot.Views;

public sealed partial class HotkeysPage : Page
{
    private readonly Hotkeys _hotkeys;
    private readonly Action _updateWarning;
    private readonly Button[] _buttons;
    private int _recording = -1;

    internal HotkeysPage(Hotkeys hotkeys, Action updateWarning)
    {
        InitializeComponent();
        _buttons = [Key0, Key1];
        _hotkeys = hotkeys;
        _updateWarning = updateWarning;
        Unloaded += (_, _) => EndRecording();
        RefreshKeys();
    }

    private void RefreshKeys()
    {
        for (int i = 0; i < _buttons.Length; i++)
        {
            _buttons[i].Content = Hotkeys.Format(_hotkeys.Current[i]);
        }
    }

    private void Record(object sender, RoutedEventArgs args)
    {
        var button = (Button)sender;
        button.Focus(FocusState.Programmatic);
        _recording = Array.IndexOf(_buttons, button);
        button.Content = "请按组合键";
        _hotkeys.Recording = Assign;
    }

    private void CancelRecording(object sender, RoutedEventArgs args) => EndRecording();

    internal void EndRecording()
    {
        _recording = -1;
        _hotkeys.Recording = null;
        RefreshKeys();
    }

    private void CaptureKey(object sender, KeyRoutedEventArgs args)
    {
        if (_recording >= 0)
        {
            args.Handled = true;
            int key = (int)args.OriginalKey;
            if (key == (int)VirtualKey.Escape)
            {
                EndRecording();
            }
            else if (key is not (16 or 17 or 18 or 91 or 92 or >= 160 and <= 165))
            {
                int modifiers = 0;
                if (PInvoke.GetKeyState((int)VirtualKey.Menu) < 0) modifiers |= 1;
                if (PInvoke.GetKeyState((int)VirtualKey.Control) < 0) modifiers |= 2;
                if (PInvoke.GetKeyState((int)VirtualKey.Shift) < 0) modifiers |= 4;
                if (PInvoke.GetKeyState((int)VirtualKey.LeftWindows) < 0 || PInvoke.GetKeyState((int)VirtualKey.RightWindows) < 0) modifiers |= 8;
                if (modifiers != 0)
                {
                    Assign((modifiers << 8) | key);
                }
                else
                {
                    _buttons[_recording].Content = "请同时按下修饰键";
                }
            }
        }
    }

    private void Assign(int chord)
    {
        var next = (int[])_hotkeys.Current.Clone();
        next[_recording] = chord;
        _hotkeys.Apply(next);
        _updateWarning();
        EndRecording();
    }

    private void Clear(object sender, RoutedEventArgs args)
    {
        _recording = int.Parse((string)((Button)sender).Tag);
        Assign(0);
    }

    private void Reset(object sender, RoutedEventArgs args)
    {
        _hotkeys.Apply(Hotkeys.Defaults);
        _updateWarning();
        RefreshKeys();
    }
}
