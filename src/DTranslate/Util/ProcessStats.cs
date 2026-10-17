using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DTranslate.Util;

/// <summary>
/// A snapshot of how the process is doing, for the log: page faults show memory being read back
/// from disk, CPU time against wall time shows waiting rather than working, GC pauses show the
/// garbage collector.
/// </summary>
internal readonly partial record struct ProcessStats(uint PageFaults, long WorkingSetMb, double CpuMs, double GcPauseMs, int Gen2)
{
    public static ProcessStats Take()
    {
        var counters = new ProcessMemoryCounters { cb = (uint)Marshal.SizeOf<ProcessMemoryCounters>() };
        GetProcessMemoryInfo(GetCurrentProcess(), ref counters, counters.cb);
        using var process = Process.GetCurrentProcess();
        return new ProcessStats(counters.PageFaultCount, (long)(counters.WorkingSetSize / (1024 * 1024)),
            process.TotalProcessorTime.TotalMilliseconds, GC.GetTotalPauseDuration().TotalMilliseconds, GC.CollectionCount(2));
    }

    /// <summary>What happened since <paramref name="before"/>, e.g. "page faults +1234, CPU 80 ms, GC pause 0 ms, WS 96 MB".</summary>
    public string Since(ProcessStats before) =>
        $"page faults +{PageFaults - before.PageFaults}, CPU {CpuMs - before.CpuMs:F0} ms, " +
        $"GC pause {GcPauseMs - before.GcPauseMs:F0} ms ({Gen2 - before.Gen2} gen2), working set {WorkingSetMb} MB";

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCounters
    {
        public uint cb;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessMemoryInfo(nint process, ref ProcessMemoryCounters counters, uint size);

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();
}
