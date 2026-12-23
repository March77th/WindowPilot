using System.Runtime.InteropServices;
using Windows.System;

namespace WindowPilot.Interop;

internal static class Keyboard
{
    [DllImport("user32.dll")]
    internal static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    internal static extern bool UnregisterHotKey(nint window, int id);
    [DllImport("user32.dll")]
    internal static extern short GetKeyState(VirtualKey key);
}
