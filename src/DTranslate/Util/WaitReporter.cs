using System.Diagnostics;

namespace DTranslate.Util;

/// <summary>
/// While the log is on and something takes long, writes once a second what the process was doing
/// meanwhile: CPU and JIT mean working, hard faults mean reading from disk, none of these means
/// waiting (for the network, a lock or the thread pool). A thread of its own, so a busy UI thread
/// or a starved thread pool does not silence it; a late tick shows up in its own timing.
/// </summary>
internal sealed class WaitReporter : IDisposable
{
    private const int EveryMs = 1000;

    private readonly ManualResetEventSlim _done = new();
    private readonly string _what;
    private readonly Stopwatch _watch = Stopwatch.StartNew();

    private WaitReporter(string what)
    {
        _what = what;
        new Thread(Run) { IsBackground = true, Name = "wait-reporter" }.Start();
    }

    /// <summary>Null when the log is off: then nothing is measured.</summary>
    public static WaitReporter? Start(string what) => Log.IsEnabled ? new WaitReporter(what) : null;

    private void Run()
    {
        var previous = ProcessStats.Take(withHardFaults: true);
        var previousAt = 0L;
        while (!_done.Wait(EveryMs))
        {
            var now = ProcessStats.Take(withHardFaults: true);
            var at = _watch.ElapsedMilliseconds;
            Log.Info($"{_what}: still waiting at {at} ms; last {at - previousAt} ms: {now.Since(previous)}; " +
                     $"thread pool {ThreadPool.ThreadCount} threads, {ThreadPool.PendingWorkItemCount} queued");
            previous = now;
            previousAt = at;
        }
    }

    public void Dispose() => _done.Set();
}
