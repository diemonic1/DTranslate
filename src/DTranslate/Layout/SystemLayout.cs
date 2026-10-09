using DTranslate.Native;
using DTranslate.Util;

namespace DTranslate.Layout;

/// <summary>Switches the keyboard layout of the window the user is typing in.</summary>
internal static unsafe class SystemLayout
{
    private const ushort LangRussian = 0x19;
    private const ushort LangEnglish = 0x09;

    /// <summary>
    /// Moves <paramref name="window"/> to an installed Russian or English layout. Does nothing
    /// if it already uses one, or if no such layout is installed.
    /// </summary>
    public static void SwitchTo(nint window, LayoutConverter.Direction direction)
    {
        if (window == 0) return;
        var wanted = direction == LayoutConverter.Direction.ToRussian ? LangRussian : LangEnglish;

        var thread = Win32.GetWindowThreadProcessId(window, out _);
        var current = Win32.GetKeyboardLayout(thread);
        if (PrimaryLanguage(current) == wanted) return;

        var count = Win32.GetKeyboardLayoutList(0, null);
        if (count <= 0) return;
        var layouts = stackalloc nint[count];
        count = Win32.GetKeyboardLayoutList(count, layouts);
        for (var i = 0; i < count; i++)
        {
            if (PrimaryLanguage(layouts[i]) != wanted) continue;
            // Layouts are per thread on Windows, so the request goes to the target window itself.
            if (!Win32.PostMessage(window, Win32.WM_INPUTLANGCHANGEREQUEST, 0, layouts[i]))
                Log.Info("WM_INPUTLANGCHANGEREQUEST could not be posted");
            return;
        }
        Log.Info($"No installed keyboard layout for language 0x{wanted:X2}");
    }

    private static ushort PrimaryLanguage(nint hkl) => (ushort)((long)hkl & 0x3FF);
}
