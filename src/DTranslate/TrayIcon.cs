using System.Buffers.Binary;
using System.Runtime.InteropServices;
using DTranslate.Native;
using DTranslate.Util;
using DTranslate.Localization;

namespace DTranslate;

/// <summary>
/// The notification-area icon, drawn with Shell_NotifyIcon directly. Its menu is a native popup
/// menu, which opens instantly and follows the system light/dark theme.
/// </summary>
internal sealed unsafe class TrayIcon : IDisposable
{
    private const int CallbackMessage = Win32.WM_APP + 1;
    private const uint IconId = 1;
    private const uint MenuSettings = 1;
    private const uint MenuExit = 2;

    private readonly HostWindow _host;
    private readonly int _taskbarCreated;
    private nint _icon;
    private bool _added;
    private bool _wanted;

    public TrayIcon(HostWindow host)
    {
        _host = host;
        _taskbarCreated = Win32.RegisterWindowMessage("TaskbarCreated");
        _host.AddHandler(OnMessage);

        try
        {
            Win32.SetPreferredAppMode(1); // AllowDark
            Win32.FlushMenuThemes();
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException)
        {
            // Older Windows: menus stay light.
        }

        _icon = LoadIcon();
    }

    /// <summary>Whether the icon is meant to be in the notification area.</summary>
    public bool IsVisible => _wanted;

    public void Show()
    {
        _wanted = true;
        if (!_added) Add();
    }

    public void Hide()
    {
        _wanted = false;
        Remove();
    }

    public event Action? SettingsRequested;
    public event Action? ExitRequested;

    /// <summary>Shows a short notification next to the icon.</summary>
    public void Notify(string title, string message, bool warning = true)
    {
        // Windows shows balloons only for an icon that is there.
        if (!_added) return;
        var data = NewData();
        data.uFlags = Win32.NIF_INFO;
        data.dwInfoFlags = warning ? Win32.NIIF_WARNING : Win32.NIIF_INFO;
        Win32.CopyToFixed(data.szInfoTitle, 64, title);
        Win32.CopyToFixed(data.szInfo, 256, message);
        Win32.Shell_NotifyIcon(Win32.NIM_MODIFY, ref data);
    }

    private void Add()
    {
        var data = NewData();
        data.uFlags = Win32.NIF_MESSAGE | Win32.NIF_ICON | Win32.NIF_TIP | Win32.NIF_SHOWTIP;
        data.uCallbackMessage = CallbackMessage;
        data.hIcon = _icon;
        Win32.CopyToFixed(data.szTip, 128, "DTranslate");
        _added = Win32.Shell_NotifyIcon(Win32.NIM_ADD, ref data);
        data.uVersion = Win32.NOTIFYICON_VERSION_4;
        Win32.Shell_NotifyIcon(Win32.NIM_SETVERSION, ref data);
        if (!_added) Log.Info("Shell_NotifyIcon(NIM_ADD) failed");
    }

    private Win32.NOTIFYICONDATAW NewData() => new()
    {
        cbSize = (uint)Marshal.SizeOf<Win32.NOTIFYICONDATAW>(),
        hWnd = _host.Handle,
        uID = IconId,
    };

    private bool OnMessage(int msg, nint wParam, nint lParam)
    {
        if (msg == _taskbarCreated)
        {
            // Explorer restarted: the icon is gone and must be added again, if it is wanted.
            _added = false;
            if (_wanted) Add();
            return false;
        }
        if (msg != CallbackMessage) return false;

        switch ((int)Win32.LoWord(lParam))
        {
            // Both buttons open the menu. With NOTIFYICON_VERSION_4 a left click arrives as
            // NIN_SELECT (Enter/Space as NIN_KEYSELECT), with the icon's position in wParam.
            case Win32.WM_CONTEXTMENU:
            case Win32.NIN_SELECT:
            case Win32.NIN_KEYSELECT:
                ShowMenu(Win32.LoWord(wParam), Win32.HiWordSigned(wParam));
                break;
        }
        return true;
    }

    private void ShowMenu(int x, int y)
    {
        var menu = Win32.CreatePopupMenu();
        try
        {
            Win32.AppendMenu(menu, Win32.MF_STRING, MenuSettings, Loc.T("tray.settings"));
            Win32.AppendMenu(menu, Win32.MF_SEPARATOR, 0, null);
            Win32.AppendMenu(menu, Win32.MF_STRING, MenuExit, Loc.T("tray.exit"));
            Win32.SetMenuDefaultItem(menu, MenuSettings, 0);

            // Required so the menu closes when the user clicks elsewhere.
            Win32.SetForegroundWindow(_host.Handle);
            var command = Win32.TrackPopupMenuEx(menu,
                Win32.TPM_RETURNCMD | Win32.TPM_NONOTIFY | Win32.TPM_RIGHTBUTTON | Win32.TPM_BOTTOMALIGN,
                (short)x, y, _host.Handle, 0);
            Win32.PostMessage(_host.Handle, Win32.WM_NULL, 0, 0);

            switch ((uint)command)
            {
                case MenuSettings: SettingsRequested?.Invoke(); break;
                case MenuExit: ExitRequested?.Invoke(); break;
            }
        }
        finally
        {
            Win32.DestroyMenu(menu);
        }
    }

    /// <summary>Picks the entry of the embedded .ico closest to the small-icon size at the current DPI.</summary>
    private static nint LoadIcon()
    {
        using var stream = typeof(TrayIcon).Assembly.GetManifestResourceStream("app.ico");
        if (stream is null) return 0;
        var ico = new byte[stream.Length];
        stream.ReadExactly(ico);

        var size = Win32.GetSystemMetricsForDpi(Win32.SM_CXSMICON, Win32.GetDpiForSystem());
        var count = BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(4));
        int bestOffset = 0, bestLength = 0, bestSize = int.MaxValue;
        for (var i = 0; i < count; i++)
        {
            var entry = ico.AsSpan(6 + i * 16);
            var width = entry[0] == 0 ? 256 : entry[0];
            var length = BinaryPrimitives.ReadInt32LittleEndian(entry[8..]);
            var offset = BinaryPrimitives.ReadInt32LittleEndian(entry[12..]);
            // Prefer the smallest image that is not smaller than needed.
            var rank = width >= size ? width - size : 1000 + size - width;
            if (rank < bestSize)
            {
                bestSize = rank;
                bestOffset = offset;
                bestLength = length;
            }
        }
        if (bestLength == 0) return 0;

        fixed (byte* image = &ico[bestOffset])
        {
            return Win32.CreateIconFromResourceEx(image, (uint)bestLength, true, 0x00030000, size, size, 0);
        }
    }

    private void Remove()
    {
        if (!_added) return;
        var data = NewData();
        Win32.Shell_NotifyIcon(Win32.NIM_DELETE, ref data);
        _added = false;
    }

    public void Dispose()
    {
        Remove();
        if (_icon != 0)
        {
            Win32.DestroyIcon(_icon);
            _icon = 0;
        }
    }
}
