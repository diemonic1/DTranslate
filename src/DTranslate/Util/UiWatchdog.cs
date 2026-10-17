using System.Diagnostics;
using System.Windows.Threading;

namespace DTranslate.Util;

/// <summary>
/// While the log is on, notes every time the UI thread could not answer for a while: a shortcut
/// pressed then waits until it is free, with no loading bar.
/// </summary>
internal static class UiWatchdog
{
    private const int CheckEveryMs = 100;
    private const int ReportAfterMs = 250;

    private static Thread? _thread;

    public static void Start(Dispatcher dispatcher)
    {
        if (_thread is not null) return;
        _thread = new Thread(() => Watch(dispatcher)) { IsBackground = true, Name = "ui-watchdog" };
        _thread.Start();
    }

    private static void Watch(Dispatcher dispatcher)
    {
        while (!dispatcher.HasShutdownStarted)
        {
            Thread.Sleep(CheckEveryMs);
            if (!Log.IsEnabled) continue;
            var watch = Stopwatch.StartNew();
            var stats = ProcessStats.Take();
            using var answered = new ManualResetEventSlim();
            // The highest priority: only work that really holds the thread delays it, not queued
            // rendering or animations (Input would wait behind those).
            dispatcher.BeginInvoke(DispatcherPriority.Send, () => answered.Set());
            if (answered.Wait(ReportAfterMs)) continue;
            var since = DateTime.Now.AddMilliseconds(-watch.ElapsedMilliseconds);
            answered.Wait();
            Log.Info($"UI thread was busy for {watch.ElapsedMilliseconds} ms (since {Log.Time(since)}); {ProcessStats.Take().Since(stats)}");
        }
    }
}
