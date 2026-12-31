using WindowPilot.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Win32;
using WindowPilot.Services;
using Windows.System;

namespace WindowPilot.Views;

public sealed partial class HotkeysPage : Page
{
    private HotkeysViewModel Model { get; }

    internal HotkeysPage(Hotkeys hotkeys, Action updateWarning)
    {
        Model = new(hotkeys, updateWarning);
        InitializeComponent();
        Unloaded += (_, _) => EndRecording();
    }

    private void ConfirmReset(object sender, RoutedEventArgs args) =>
        ConfirmFlyout.Show((Button)sender, "确定要恢复默认快捷键吗？", "恢复", Model.ResetCommand);

    private void Record(object sender, RoutedEventArgs args)
    {
        ((Button)sender).Focus(FocusState.Programmatic);
        Model.Record(ReferenceEquals(sender, Key0) ? Shortcut.Center : Shortcut.Panel);
    }

    private void CancelRecording(object sender, RoutedEventArgs args) => EndRecording();

    internal void EndRecording() => Model.EndRecording();

    private void CaptureKey(object sender, KeyRoutedEventArgs args)
    {
        if (Model.IsRecording)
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
                    Model.Assign((modifiers << 8) | key);
                }
                else
                {
                    Model.Prompt = "请同时按下修饰键";
                }
            }
        }
    }
}
