using System.Windows.Interop;

namespace DTranslate.Native;

/// <summary>
/// An invisible top-level window that receives everything the app gets from Windows outside of
/// its visible windows: hotkeys, tray icon clicks, and clipboard render requests.
/// </summary>
/// <remarks>
/// It is a real top-level window rather than a message-only one, because the shell announces a
/// restarted taskbar (<c>TaskbarCreated</c>) by broadcast, and broadcasts skip message-only windows.
/// </remarks>
internal sealed class HostWindow : IDisposable
{
    public delegate bool MessageHandler(int msg, nint wParam, nint lParam);

    private readonly HwndSource _source;
    private readonly List<MessageHandler> _handlers = new();

    public HostWindow()
    {
        var parameters = new HwndSourceParameters("DTranslate.Host")
        {
            Width = 0,
            Height = 0,
            PositionX = -32000,
            PositionY = -32000,
            WindowStyle = unchecked((int)0x80000000), // WS_POPUP, never shown
            ExtendedWindowStyle = 0x00000080,          // WS_EX_TOOLWINDOW: no taskbar button
        };
        _source = new HwndSource(parameters);
        _source.AddHook(WndProc);
    }

    public nint Handle => _source.Handle;

    /// <summary>Adds a handler; it returns true when it consumed the message.</summary>
    public void AddHandler(MessageHandler handler) => _handlers.Add(handler);

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        foreach (var handler in _handlers)
        {
            if (handler(msg, wParam, lParam))
            {
                handled = true;
                break;
            }
        }
        return 0;
    }

    public void Dispose()
    {
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }
}
