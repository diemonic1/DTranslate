using System.Diagnostics;
using System.Windows.Threading;

namespace DTranslate.Util;

/// <summary>
/// While the log is on, notes every time the UI thread could not answer for a while: a shortcut
/// pressed then waits until it is free, with no loading bar. A long hang also gets the thread's
/// call stack, to show what it is stuck in.
/// </summary>
internal static class UiWatchdog
{
    private const int CheckEveryMs = 100;
    private const int ReportAfterMs = 250;
    /// <summary>The first stack after this long, then again every <see cref="StackEveryMs"/> while it lasts.</summary>
    private const int StackAfterMs = 1000;
    private const int StackEveryMs = 5000;

    private static Thread? _thread;
    private static uint _uiThreadId;

    /// <summary>Call on the UI thread.</summary>
    public static void Start(Dispatcher dispatcher)
    {
        if (_thread is not null) return;
        _uiThreadId = ThreadStack.CurrentNativeId();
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
            var hardBefore = ProcessStats.Take(withHardFaults: true);
            string? lastStack = null;
            var nextStackAt = StackAfterMs;
            while (!answered.Wait(Math.Max(1, nextStackAt - (int)watch.ElapsedMilliseconds)))
            {
                lastStack = LogStack(watch.ElapsedMilliseconds, since, lastStack);
                nextStackAt = (int)watch.ElapsedMilliseconds + StackEveryMs;
            }
            Log.Info($"UI thread was busy for {watch.ElapsedMilliseconds} ms (since {Log.Time(since)}); {ProcessStats.Take().Since(stats)}" +
                     (lastStack is null ? "" : $"; hard faults +{ProcessStats.Take(withHardFaults: true).HardFaults - hardBefore.HardFaults}"));
        }
    }

    private static long UserIdleMs()
    {
        var info = new LastInputInfo { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<LastInputInfo>() };
        return GetLastInputInfo(ref info) ? (uint)Environment.TickCount - info.dwTime : -1;
    }

    /// <summary>False while the workstation is locked or a secure desktop (UAC) is up.</summary>
    private static bool InputDesktopReachable()
    {
        var desktop = OpenInputDesktop(0, false, 0x0001); // DESKTOP_READOBJECTS
        if (desktop == 0) return false;
        CloseDesktop(desktop);
        return true;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint cbSize;
        public uint dwTime;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint OpenInputDesktop(uint flags, bool inherit, uint access);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool CloseDesktop(nint desktop);

    /// <summary>Logs the UI thread's stack, unless it is the same as last time. Returns it.</summary>
    private static string? LogStack(long busyMs, DateTime since, string? previous)
    {
        try
        {
            // Only a waiting thread is suspended (see ThreadStack): its CPU time must stand still.
            var cpuBefore = ThreadStack.CpuTime(_uiThreadId);
            Thread.Sleep(50);
            var cpuAfter = ThreadStack.CpuTime(_uiThreadId);
            if (cpuBefore < 0 || cpuAfter != cpuBefore)
            {
                Log.Info($"UI thread busy for {busyMs} ms so far (since {Log.Time(since)}), running, not waiting: " +
                         $"{(cpuAfter - cpuBefore) / 10_000.0:F0} ms CPU in the last 50 ms; no stack taken");
                return previous;
            }
            var stack = ThreadStack.Capture(_uiThreadId);
            // Waiting in GetMessage means idle with nothing delivered to it: then what the
            // system was doing matters (the user away, the screen locked, the app throttled).
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            var context = $"user idle {UserIdleMs()} ms, input desktop {(InputDesktopReachable() ? "reachable" : "not reachable (locked?)")}, " +
                          $"priority {process.PriorityClass}, foreground window {Log.Window(Native.Win32.GetForegroundWindow())}";
            Log.Info(stack == previous
                ? $"UI thread still stuck at {busyMs} ms, same stack; {context}"
                : $"UI thread stuck for {busyMs} ms so far (since {Log.Time(since)}), waiting; {context}; {stack}");
            return stack;
        }
        catch (Exception e)
        {
            Log.Error("UI thread stack could not be taken", e);
            return previous;
        }
    }
}
