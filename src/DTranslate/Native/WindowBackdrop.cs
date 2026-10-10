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
/// </remarks>
internal static class WindowBackdrop
{
    /// <param name="seeThrough">True: no backdrop, see-through client area. False: back to the Fluent theme's Mica.</param>
    public static void Apply(Window window, bool seeThrough)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0 || HwndSource.FromHwnd(hwnd)?.CompositionTarget is not { } target) return;
        if (seeThrough)
        {
            target.BackgroundColor = Colors.Transparent;
            var margins = new Win32.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            Win32.DwmExtendFrameIntoClientArea(hwnd, ref margins);
        }
        var region = seeThrough ? Win32.CreateRectRgn(0, 0, -1, -1) : 0;
        var blur = new Win32.DWM_BLURBEHIND
        {
            dwFlags = Win32.DWM_BB_ENABLE | (seeThrough ? Win32.DWM_BB_BLURREGION : 0),
            fEnable = seeThrough ? 1 : 0,
            hRgnBlur = region,
        };
        Win32.DwmEnableBlurBehindWindow(hwnd, ref blur);
        if (region != 0) Win32.DeleteObject(region);
        var type = seeThrough ? Win32.DWMSBT_NONE : Win32.DWMSBT_MAINWINDOW;
        Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_SYSTEMBACKDROP_TYPE, ref type, sizeof(int));
    }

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
