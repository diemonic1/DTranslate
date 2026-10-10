using System.Runtime.InteropServices;
using DTranslate.Native;

namespace DTranslate.Input;

/// <summary>Synthesizes Ctrl+C / Ctrl+V for the window the user is working in.</summary>
internal static class KeyboardInjector
{
    /// <summary>Tags our own key presses, so the popup's Ctrl+C hook can tell them from the user's.</summary>
    public const nint Marker = 0x4454524E; // "DTRN"

    /// <summary>
    /// Waits until the keys of the triggering shortcut are physically released.
    /// </summary>
    /// <remarks>
    /// A held Alt or Shift would turn the injected Ctrl+C into Ctrl+Alt+C or Ctrl+Shift+C at the
    /// target. Ctrl is exempt: it is part of the chord we send anyway, so waiting for it would only
    /// add delay for someone who keeps it pressed.
    /// </remarks>
    public static async Task<bool> WaitForReleaseAsync(HotkeyGesture trigger, int timeoutMs = 2000)
    {
        var watched = new List<int> { Win32.VK_MENU, Win32.VK_SHIFT, Win32.VK_LWIN, Win32.VK_RWIN };
        if (!trigger.IsEmpty) watched.Add(trigger.VirtualKey);

        var waited = 0;
        while (watched.Any(IsDown))
        {
            if (waited >= timeoutMs) return false;
            await Task.Delay(10);
            waited += 10;
        }
        return true;
    }

    public static bool IsDown(int vk) => (Win32.GetAsyncKeyState(vk) & 0x8000) != 0;

    public static bool SendCopy() => SendCtrlChord(Win32.VK_C);

    public static bool SendPaste() => SendCtrlChord(Win32.VK_V);

    /// <summary>
    /// Sends Ctrl+<paramref name="vk"/> as one atomic SendInput batch. Ctrl is pressed and released
    /// only if the user is not already holding it, so their own key state is left as it was.
    /// </summary>
    private static unsafe bool SendCtrlChord(ushort vk)
    {
        var ctrlHeld = IsDown(Win32.VK_CONTROL);
        var inputs = stackalloc Win32.INPUT[4];
        var count = 0;
        if (!ctrlHeld) inputs[count++] = Key(Win32.VK_CONTROL, up: false);
        inputs[count++] = Key(vk, up: false);
        inputs[count++] = Key(vk, up: true);
        if (!ctrlHeld) inputs[count++] = Key(Win32.VK_CONTROL, up: true);

        var sent = Win32.SendInput((uint)count, inputs, Marshal.SizeOf<Win32.INPUT>());
        return sent == count;
    }

    private static Win32.INPUT Key(ushort vk, bool up) => new()
    {
        type = Win32.INPUT_KEYBOARD,
        U = new Win32.InputUnion
        {
            ki = new Win32.KEYBDINPUT { wVk = vk, dwFlags = up ? Win32.KEYEVENTF_KEYUP : 0, dwExtraInfo = Marker },
        },
    };
}
