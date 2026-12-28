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

    /// <param name="slow">Hold the keys longer, for a fullscreen game that may run at a low frame rate.</param>
    public static Task<bool> SendCopyAsync(bool slow = false) => SendCtrlChordAsync(Win32.VK_C, slow);

    public static Task<bool> SendPasteAsync(bool slow = false) => SendCtrlChordAsync(Win32.VK_V, slow);

    /// <summary>
    /// Taps an unassigned key while the user still holds the shortcut's Alt or Win.
    /// </summary>
    /// <remarks>
    /// Alt pressed and released with nothing in between opens the menu bar or keyboard navigation
    /// in many programs (GitHub Desktop and other Electron apps, classic menus), which also drops
    /// the selection. Our own shortcut key never reaches the program, so to the program the Alt
    /// looks alone. One meaningless key in between makes it an ordinary chord. Win alone opens Start.
    /// </remarks>
    public static void MaskModifierRelease(HotkeyGesture trigger)
    {
        if ((trigger.Modifiers & (System.Windows.Input.ModifierKeys.Alt | System.Windows.Input.ModifierKeys.Windows)) == 0) return;
        Send(Key(Win32.VK_UNASSIGNED, up: false), Key(Win32.VK_UNASSIGNED, up: true));
    }

    /// <summary>
    /// Sends Ctrl+<paramref name="vk"/> with short pauses between the key events. Ctrl is pressed
    /// and released only if the user is not already holding it, so their key state stays as it was.
    /// </summary>
    /// <remarks>
    /// Games, the Steam overlay and other programs that poll the keyboard once a frame miss a chord
    /// that comes as one instant batch: by their next frame every key is already up. Holding each
    /// key a little longer than a frame works for them and costs ordinary programs about 0.1 s.
    /// </remarks>
    private static async Task<bool> SendCtrlChordAsync(ushort vk, bool slow)
    {
        var gap = slow ? 40 : 25;
        var hold = slow ? 80 : 45;
        var ctrlHeld = IsDown(Win32.VK_CONTROL);
        var sent = true;
        if (!ctrlHeld)
        {
            sent &= Send(Key(Win32.VK_CONTROL, up: false));
            await Task.Delay(gap);
        }
        sent &= Send(Key(vk, up: false));
        await Task.Delay(hold);
        sent &= Send(Key(vk, up: true));
        if (!ctrlHeld)
        {
            await Task.Delay(gap);
            sent &= Send(Key(Win32.VK_CONTROL, up: true));
        }
        return sent;
    }

    private static unsafe bool Send(params ReadOnlySpan<Win32.INPUT> keys)
    {
        fixed (Win32.INPUT* inputs = keys)
            return Win32.SendInput((uint)keys.Length, inputs, Marshal.SizeOf<Win32.INPUT>()) == keys.Length;
    }

    /// <remarks>
    /// The scan code is what a real keyboard sends too. Browsers derive <c>KeyboardEvent.code</c> from
    /// it, and without it that is empty: Telegram Web then does not recognize Ctrl+C, moves the focus
    /// to its message box, and the selection is gone before it is copied.
    /// </remarks>
    internal static Win32.INPUT Key(ushort vk, bool up) => new()
    {
        type = Win32.INPUT_KEYBOARD,
        U = new Win32.InputUnion
        {
            ki = new Win32.KEYBDINPUT
            {
                wVk = vk,
                wScan = (ushort)Win32.MapVirtualKey(vk, Win32.MAPVK_VK_TO_VSC),
                dwFlags = up ? Win32.KEYEVENTF_KEYUP : 0,
                dwExtraInfo = Marker,
            },
        },
    };
}
