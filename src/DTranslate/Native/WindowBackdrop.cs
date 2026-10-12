using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace DTranslate.Native;

/// <summary>
/// Lets what is behind a window show through its background (the «Непрозрачность фона» setting),
/// while text and controls stay fully opaque.
/// </summary>
/// <remarks>
/// The windows draw their background on a layer of their own whose opacity is the setting. For the
/// transparent part to show what is behind rather than black, WPF must clear the window to
/// transparent and DWM must blend it per pixel. On Windows 11 an extended frame alone stays black;
/// "blur behind" with an empty blur region turns on the per-pixel blending without any blur.
/// The Fluent theme's (opaque) Mica backdrop is turned off, and because the theme sets it again
/// whenever the theme changes, this is reapplied after that.
/// A window with a title bar keeps the DWM frame out of its client area: extended over the whole
/// window, the frame would make the title bar see-through as well.
/// </remarks>
internal static class WindowBackdrop
{
    /// <param name="frameOverClient">
    /// True for a window without a title bar (the popup); false keeps the title bar opaque.
    /// </param>
    public static void Apply(Window window, bool frameOverClient)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0 || HwndSource.FromHwnd(hwnd)?.CompositionTarget is not { } target) return;
        target.BackgroundColor = Colors.Transparent;
        var extent = frameOverClient ? -1 : 0;
        var margins = new Win32.MARGINS { Left = extent, Right = extent, Top = extent, Bottom = extent };
        Win32.DwmExtendFrameIntoClientArea(hwnd, ref margins);

        var region = Win32.CreateRectRgn(0, 0, -1, -1);
        var blur = new Win32.DWM_BLURBEHIND { dwFlags = Win32.DWM_BB_ENABLE | Win32.DWM_BB_BLURREGION, fEnable = 1, hRgnBlur = region };
        Win32.DwmEnableBlurBehindWindow(hwnd, ref blur);
        Win32.DeleteObject(region);

        var type = Win32.DWMSBT_NONE;
        Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_SYSTEMBACKDROP_TYPE, ref type, sizeof(int));
    }

    /// <summary>
    /// Paints the title bar (and the border) in <paramref name="background"/> with
    /// <paramref name="text"/> for the title, always opaque, whatever the window's own opacity.
    /// Windows 11 only; older versions keep their usual title bar.
    /// </summary>
    public static void SetTitleBarColors(Window window, Color background, Color text)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0) return;
        var caption = ToColorRef(background);
        var title = ToColorRef(text);
        Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_CAPTION_COLOR, ref caption, sizeof(int));
        Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_BORDER_COLOR, ref caption, sizeof(int));
        Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_TEXT_COLOR, ref title, sizeof(int));
    }

    /// <summary>COLORREF is 0x00BBGGRR.</summary>
    private static int ToColorRef(Color color) => color.R | (color.G << 8) | (color.B << 16);

    /// <summary>Calls <paramref name="reapply"/> after the system theme or colours change.</summary>
    public static void OnThemeChanged(Window window, Action reapply)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        HwndSource.FromHwnd(hwnd)?.AddHook((nint _, int msg, nint _, nint _, ref bool _) =>
        {
            if (msg is Win32.WM_SETTINGCHANGE or Win32.WM_THEMECHANGED or Win32.WM_DWMCOLORIZATIONCOLORCHANGED)
                // After the Fluent theme has reacted to the same message.
                window.Dispatcher.BeginInvoke(reapply, DispatcherPriority.ContextIdle);
            return 0;
        });
    }
}
