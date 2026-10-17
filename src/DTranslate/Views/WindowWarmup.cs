using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using DTranslate.Native;
using DTranslate.Util;

namespace DTranslate.Views;

/// <summary>Renders windows once at startup, so their first real show does not wait for the graphics card.</summary>
internal static class WindowWarmup
{
    private const int Parked = -32000;
    private const int FrameTimeoutMs = 15000;

    /// <summary>
    /// Shows <paramref name="window"/> on every monitor, cloaked (drawn as usual but not put on
    /// screen), waits until it has been rendered there, then hides it and parks it off-screen.
    /// </summary>
    /// <remarks>
    /// WPF does not draw a window that lies outside every monitor, so showing it at -32000 warms
    /// nothing up. The graphics device is created with the first frame drawn on a monitor: that
    /// loads the video driver (for NVIDIA over 100 MB of DLLs) and compiles WPF's shaders. Right
    /// after Windows starts this is read from a cold disk and takes seconds. It used to happen on
    /// the loading bar's first show: the bar froze and hiding it held the UI thread for ~5 s.
    /// </remarks>
    public static async Task RenderOnScreenAsync(Window window, string name, Action? whileShown = null)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        var cloak = 1;
        var cloaked = Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_CLOAK, ref cloak, sizeof(int)) == 0;
        if (!cloaked) Log.Info($"Warm-up: {name} could not be cloaked, rendering it off-screen only");
        var total = Stopwatch.StartNew();
        try
        {
            window.Left = Parked;
            window.Top = Parked;
            window.Show();
            whileShown?.Invoke();
            await NextFramesAsync(window, firstShow: true);
            if (cloaked)
            {
                var monitors = Win32.Monitors();
                for (var i = 0; i < monitors.Count; i++)
                {
                    var watch = Stopwatch.StartNew();
                    var m = monitors[i];
                    Win32.SetWindowPos(hwnd, 0, m.Left + 40, m.Top + 40, 0, 0,
                        Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
                    await NextFramesAsync(window, firstShow: false);
                    Log.Info($"Warm-up: {name} rendered on monitor {i + 1}/{monitors.Count} " +
                             $"({m.Left},{m.Top} {m.Right - m.Left}x{m.Bottom - m.Top}) in {watch.ElapsedMilliseconds} ms");
                }
            }
            var hiding = Stopwatch.StartNew();
            window.Hide(); // waits for the render thread to finish with the window
            Log.Info($"Warm-up: {name} hidden in {hiding.ElapsedMilliseconds} ms, {total.ElapsedMilliseconds} ms in all");
        }
        finally
        {
            Win32.SetWindowPos(hwnd, 0, Parked, Parked, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
            if (cloaked)
            {
                var uncloak = 0;
                Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_CLOAK, ref uncloak, sizeof(int));
            }
        }
    }

    /// <summary>
    /// Waits for a few rendered frames: for the first show, ContentRendered (raised after the
    /// first frame), then three ticks of the render loop and an idle pass of the dispatcher.
    /// </summary>
    private static async Task NextFramesAsync(Window window, bool firstShow)
    {
        if (firstShow) await WaitAsync(handler => window.ContentRendered += handler, handler => window.ContentRendered -= handler);
        for (var i = 0; i < 3; i++)
            await WaitAsync(handler => CompositionTarget.Rendering += handler, handler => CompositionTarget.Rendering -= handler);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
    }

    private static async Task WaitAsync(Action<EventHandler> subscribe, Action<EventHandler> unsubscribe)
    {
        var raised = new TaskCompletionSource();
        void OnRaised(object? sender, EventArgs e) => raised.TrySetResult();
        subscribe(OnRaised);
        try
        {
            await Task.WhenAny(raised.Task, Task.Delay(FrameTimeoutMs));
        }
        finally
        {
            unsubscribe(OnRaised);
        }
    }
}
