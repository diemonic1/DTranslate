using System.Windows.Input;
using DTranslate.Native;

namespace DTranslate.Input;

/// <summary>A global shortcut such as <c>Ctrl+Alt+Space</c>, stored in settings as text.</summary>
public readonly record struct HotkeyGesture(ModifierKeys Modifiers, Key Key)
{
    public bool IsEmpty => Key == Key.None;

    public int VirtualKey => KeyInterop.VirtualKeyFromKey(Key);

    public uint NativeModifiers =>
        ((Modifiers & ModifierKeys.Alt) != 0 ? Win32.MOD_ALT : 0) |
        ((Modifiers & ModifierKeys.Control) != 0 ? Win32.MOD_CONTROL : 0) |
        ((Modifiers & ModifierKeys.Shift) != 0 ? Win32.MOD_SHIFT : 0) |
        ((Modifiers & ModifierKeys.Windows) != 0 ? Win32.MOD_WIN : 0);

    /// <summary>
    /// Whether the gesture is safe to take over globally: a modifier is required, except for
    /// function keys, so that ordinary typing never triggers it.
    /// </summary>
    public bool IsValid =>
        !IsEmpty && !IsModifierKey(Key) && (Modifiers != ModifierKeys.None || Key is >= Key.F1 and <= Key.F24);

    public override string ToString()
    {
        if (IsEmpty) return "";
        var parts = new List<string>(5);
        if ((Modifiers & ModifierKeys.Control) != 0) parts.Add("Ctrl");
        if ((Modifiers & ModifierKeys.Alt) != 0) parts.Add("Alt");
        if ((Modifiers & ModifierKeys.Shift) != 0) parts.Add("Shift");
        if ((Modifiers & ModifierKeys.Windows) != 0) parts.Add("Win");
        parts.Add(KeyName(Key));
        return string.Join("+", parts);
    }

    public static HotkeyGesture Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return default;

        var modifiers = ModifierKeys.None;
        var key = Key.None;
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": modifiers |= ModifierKeys.Control; break;
                case "alt": modifiers |= ModifierKeys.Alt; break;
                case "shift": modifiers |= ModifierKeys.Shift; break;
                case "win" or "windows": modifiers |= ModifierKeys.Windows; break;
                default: key = ParseKey(raw); break;
            }
        }
        return key == Key.None ? default : new HotkeyGesture(modifiers, key);
    }

    public static bool IsModifierKey(Key key) => key is
        Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or
        Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin;

    private static string KeyName(Key key) => key switch
    {
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        Key.OemTilde => "`",
        Key.OemMinus => "-",
        Key.OemPlus => "=",
        Key.OemOpenBrackets => "[",
        Key.OemCloseBrackets => "]",
        Key.OemSemicolon => ";",
        Key.OemQuotes => "'",
        Key.OemComma => ",",
        Key.OemPeriod => ".",
        Key.OemQuestion => "/",
        Key.OemBackslash or Key.OemPipe => "\\",
        Key.Return => "Enter",
        Key.Next => "PageDown",
        Key.Prior => "PageUp",
        _ => key.ToString(),
    };

    private static Key ParseKey(string name)
    {
        if (name.Length == 1 && char.IsAsciiDigit(name[0])) return Key.D0 + (name[0] - '0');
        var symbol = name switch
        {
            "`" => Key.OemTilde,
            "-" => Key.OemMinus,
            "=" => Key.OemPlus,
            "[" => Key.OemOpenBrackets,
            "]" => Key.OemCloseBrackets,
            ";" => Key.OemSemicolon,
            "'" => Key.OemQuotes,
            "," => Key.OemComma,
            "." => Key.OemPeriod,
            "/" => Key.OemQuestion,
            "\\" => Key.OemPipe,
            _ => Key.None,
        };
        if (symbol != Key.None) return symbol;
        return Enum.TryParse<Key>(name, ignoreCase: true, out var key) ? key : Key.None;
    }
}
