using System.Runtime.InteropServices;
using System.Windows.Threading;
using DTranslate.Input;

namespace DTranslate.Native;

/// <summary>
/// Watches mouse clicks, Esc and Ctrl+C system-wide while the translation popup is open.
/// </summary>
/// <remarks>
/// The popup never takes the focus (so the selection in the source program survives clicks on
/// it), which means it gets no "deactivated" event and no key presses. Low-level hooks are the
/// way to learn that the user clicked elsewhere or pressed Esc. They are installed only while
/// the popup is visible.
/// </remarks>
internal static unsafe class OutsideInputWatcher
{
    private static nint _mouseHook;
    private static nint _keyboardHook;
    private static Func<Win32.POINT, bool>? _onMouseDown;
    private static Func<bool>? _onEscape;
    private static Func<bool>? _onCopy;

    /// <param name="onMouseDown">Called for every button press; the handler decides what to do.</param>
    /// <param name="onEscape">Called on Esc; returns true to swallow the key.</param>
    /// <param name="onCopy">Called on Ctrl+C typed by the user (not our own injected copy); returns true to swallow it.</param>
    public static void Start(Func<Win32.POINT, bool> onMouseDown, Func<bool> onEscape, Func<bool> onCopy)
    {
        _onMouseDown = onMouseDown;
        _onEscape = onEscape;
        _onCopy = onCopy;
        var module = Win32.GetModuleHandle(null);
        if (_mouseHook == 0)
            _mouseHook = Win32.SetWindowsHookEx(Win32.WH_MOUSE_LL, (nint)(delegate* unmanaged<int, nint, nint, nint>)&MouseProc, module, 0);
        if (_keyboardHook == 0)
            _keyboardHook = Win32.SetWindowsHookEx(Win32.WH_KEYBOARD_LL, (nint)(delegate* unmanaged<int, nint, nint, nint>)&KeyboardProc, module, 0);
    }

    public static void Stop()
    {
        if (_mouseHook != 0) Win32.UnhookWindowsHookEx(_mouseHook);
        if (_keyboardHook != 0) Win32.UnhookWindowsHookEx(_keyboardHook);
        _mouseHook = 0;
        _keyboardHook = 0;
        _onMouseDown = null;
        _onEscape = null;
        _onCopy = null;
    }

    [UnmanagedCallersOnly]
    private static nint MouseProc(int code, nint wParam, nint lParam)
    {
        if (code >= 0 && (int)wParam is Win32.WM_LBUTTONDOWN or Win32.WM_RBUTTONDOWN or Win32.WM_MBUTTONDOWN or Win32.WM_XBUTTONDOWN)
        {
            var point = ((Win32.MSLLHOOKSTRUCT*)lParam)->pt;
            var handler = _onMouseDown;
            // Hooks must return fast; the reaction runs right after on the UI thread.
            if (handler is not null) Dispatcher.CurrentDispatcher.BeginInvoke(() => handler(point));
        }
        return Win32.CallNextHookEx(_mouseHook, code, wParam, lParam);
    }

    [UnmanagedCallersOnly]
    private static nint KeyboardProc(int code, nint wParam, nint lParam)
    {
        if (code >= 0 && (int)wParam is Win32.WM_KEYDOWN or Win32.WM_SYSKEYDOWN)
        {
            var key = (Win32.KBDLLHOOKSTRUCT*)lParam;
            var handler = key->vkCode switch
            {
                Win32.VK_ESCAPE => _onEscape,
                Win32.VK_C when (int)wParam == Win32.WM_KEYDOWN && key->dwExtraInfo != KeyboardInjector.Marker &&
                                Win32.GetAsyncKeyState(Win32.VK_CONTROL) < 0 => _onCopy,
                _ => null,
            };
            if (handler is not null && handler()) return 1;
        }
        return Win32.CallNextHookEx(_keyboardHook, code, wParam, lParam);
    }
}
