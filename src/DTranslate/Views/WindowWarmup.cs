using System.Windows;
using System.Windows.Threading;

namespace DTranslate.Views;

/// <summary>Helps windows render once off-screen at startup.</summary>
internal static class WindowWarmup
{
    /// <summary>
    /// Waits until <paramref name="window"/>, just shown, has actually rendered its first frame.
    /// Showing and hiding it at once only lays it out: the render thread, the graphics device and
    /// the composition are created with the first frame, and on a cold start that costs seconds.
    /// Call it right after the window's first <see cref="Window.Show"/>: ContentRendered comes once.
    /// </summary>
    public static async Task FirstFrameAsync(Window window, int timeoutMs = 3000)
    {
        var rendered = new TaskCompletionSource();
        void OnRendered(object? sender, EventArgs e) => rendered.TrySetResult();
        window.ContentRendered += OnRendered;
        try
        {
            await Task.WhenAny(rendered.Task, Task.Delay(timeoutMs));
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        }
        finally
        {
            window.ContentRendered -= OnRendered;
        }
    }
}
