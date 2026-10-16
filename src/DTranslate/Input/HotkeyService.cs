using System.Runtime.InteropServices;
using DTranslate.Native;
using DTranslate.Util;

namespace DTranslate.Input;

public enum HotkeyAction
{
    ShowTranslation = 1,
    Replace = 2,
    FixLayout = 3,
}

/// <summary>Registers the app's global shortcuts with <c>RegisterHotKey</c>.</summary>
internal sealed class HotkeyService
{
    private readonly HostWindow _host;
    private readonly Dictionary<HotkeyAction, HotkeyGesture> _gestures = new();
    private readonly HashSet<HotkeyAction> _registered = new();
    private bool _suspended;

    public HotkeyService(HostWindow host)
    {
        _host = host;
        _host.AddHandler(OnMessage);
    }

    /// <summary>Raised on the UI thread with the action and the gesture that triggered it.</summary>
    public event Action<HotkeyAction, HotkeyGesture>? Pressed;

    /// <summary>
    /// Replaces all shortcuts. Returns the actions whose shortcut could not be registered,
    /// usually because another program already owns it.
    /// </summary>
    public IReadOnlyList<HotkeyAction> Apply(IReadOnlyDictionary<HotkeyAction, HotkeyGesture> gestures)
    {
        UnregisterAll();
        _gestures.Clear();
        foreach (var (action, gesture) in gestures) _gestures[action] = gesture;
        return _suspended ? Array.Empty<HotkeyAction>() : RegisterAll();
    }

    /// <summary>Releases all shortcuts, so the settings window can record them as ordinary keys.</summary>
    public void Suspend()
    {
        _suspended = true;
        UnregisterAll();
    }

    public IReadOnlyList<HotkeyAction> Resume()
    {
        _suspended = false;
        return RegisterAll();
    }

    public bool IsSuspended => _suspended;

    public bool IsRegistered(HotkeyAction action) => _registered.Contains(action);

    private List<HotkeyAction> RegisterAll()
    {
        var failed = new List<HotkeyAction>();
        foreach (var (action, gesture) in _gestures)
        {
            if (!gesture.IsValid || _registered.Contains(action)) continue;
            if (Win32.RegisterHotKey(_host.Handle, (int)action, gesture.NativeModifiers | Win32.MOD_NOREPEAT, (uint)gesture.VirtualKey))
            {
                Log.Info($"Shortcut registered: {action} = {gesture}");
                _registered.Add(action);
            }
            else
            {
                Log.Info($"RegisterHotKey failed for {action} ({gesture}), error {Marshal.GetLastPInvokeError()}");
                failed.Add(action);
            }
        }
        return failed;
    }

    private void UnregisterAll()
    {
        foreach (var action in _registered) Win32.UnregisterHotKey(_host.Handle, (int)action);
        _registered.Clear();
    }

    private bool OnMessage(int msg, nint wParam, nint lParam)
    {
        if (msg != Win32.WM_HOTKEY) return false;
        var action = (HotkeyAction)(int)wParam;
        // The message's post time is when the keys were pressed; a long wait in the queue means the
        // UI thread was busy (e.g. a cold start).
        var posted = Win32.GetMessageTime();
        Log.Info($"Shortcut {action} pressed at {Log.Time(Log.FromTicks(posted))}, handled {Environment.TickCount - posted} ms later");
        if (_gestures.TryGetValue(action, out var gesture)) Pressed?.Invoke(action, gesture);
        return true;
    }
}
