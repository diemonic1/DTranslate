using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DTranslate.Util;

/// <summary>
/// A snapshot of how the process is doing, for the log: page faults show memory being read back
/// (hard faults: from disk, soft ones: from RAM), CPU time against wall time shows waiting rather
/// than working, JIT shows code compiled on first use, GC pauses show the garbage collector.
/// </summary>
internal readonly partial record struct ProcessStats(
    uint PageFaults, long WorkingSetMb, double CpuMs, double GcPauseMs, int Gen2,
    long JitMethods, double JitMs, uint? HardFaults)
{
    /// <param name="withHardFaults">
    /// Also counts hard faults. That walks every process in the system (about a millisecond),
    /// so the UI watchdog, which takes a snapshot ten times a second, leaves it out.
    /// </param>
    public static ProcessStats Take(bool withHardFaults = false)
    {
        var counters = new ProcessMemoryCounters { cb = (uint)Marshal.SizeOf<ProcessMemoryCounters>() };
        GetProcessMemoryInfo(GetCurrentProcess(), ref counters, counters.cb);
        using var process = Process.GetCurrentProcess();
        return new ProcessStats(counters.PageFaultCount, (long)(counters.WorkingSetSize / (1024 * 1024)),
            process.TotalProcessorTime.TotalMilliseconds, GC.GetTotalPauseDuration().TotalMilliseconds, GC.CollectionCount(2),
            System.Runtime.JitInfo.GetCompiledMethodCount(), System.Runtime.JitInfo.GetCompilationTime().TotalMilliseconds,
            withHardFaults ? ReadHardFaults() : null);
    }

    /// <summary>What happened since <paramref name="before"/>, e.g. "page faults +1234 (hard +56), CPU 80 ms, JIT +12 methods 30 ms, …".</summary>
    public string Since(ProcessStats before)
    {
        var hard = HardFaults is { } now && before.HardFaults is { } then ? $" (hard +{now - then})" : "";
        return $"page faults +{PageFaults - before.PageFaults}{hard}, CPU {CpuMs - before.CpuMs:F0} ms, " +
               $"JIT +{JitMethods - before.JitMethods} methods {JitMs - before.JitMs:F0} ms, " +
               $"GC pause {GcPauseMs - before.GcPauseMs:F0} ms ({Gen2 - before.Gen2} gen2), working set {WorkingSetMb} MB";
    }

    /// <summary>
    /// Hard page faults of this process so far: pages read from disk (the exe, a DLL or the page
    /// file), not just mapped back from RAM. Only the system process list has this count.
    /// </summary>
    private static unsafe uint? ReadHardFaults()
    {
        const int SystemProcessInformation = 5;
        const uint InfoLengthMismatch = 0xC0000004;
        // SYSTEM_PROCESS_INFORMATION, x64: HardFaultCount at 16, UniqueProcessId at 80.
        const int HardFaultOffset = 16, ProcessIdOffset = 80;

        var pid = (nint)Environment.ProcessId;
        var size = _bufferSize;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var buffer = NativeMemory.Alloc((nuint)size);
            try
            {
                var status = NtQuerySystemInformation(SystemProcessInformation, buffer, (uint)size, out var needed);
                if (status == InfoLengthMismatch)
                {
                    size = (int)Math.Max(needed + 64 * 1024, size * 2);
                    _bufferSize = size;
                    continue;
                }
                if (status != 0) return null;
                var entry = (byte*)buffer;
                while (true)
                {
                    if (*(nint*)(entry + ProcessIdOffset) == pid) return *(uint*)(entry + HardFaultOffset);
                    var next = *(uint*)entry;
                    if (next == 0) return null;
                    entry += next;
                }
            }
            finally
            {
                NativeMemory.Free(buffer);
            }
        }
        return null;
    }

    private static int _bufferSize = 512 * 1024;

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

    [LibraryImport("ntdll.dll")]
    private static unsafe partial uint NtQuerySystemInformation(int infoClass, void* buffer, uint length, out uint returnLength);
}
