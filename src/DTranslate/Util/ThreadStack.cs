using System.Runtime.InteropServices;
using System.Text;

namespace DTranslate.Util;

/// <summary>
/// The native call stack of another thread of this process, for the log: when the UI thread
/// hangs, the system functions at the top of its stack say what it waits for (a window message,
/// a COM call, the clipboard, the renderer…). Managed frames have no names here; their modules do.
/// </summary>
/// <remarks>
/// The thread is suspended only for the unwinding itself, and only while it waits rather than
/// runs (its CPU time stands still): then it is outside managed code, so suspending it cannot
/// hold up the garbage collector. Nothing is allocated while it is suspended.
/// </remarks>
internal static unsafe partial class ThreadStack
{
    private const int MaxFrames = 48;

    // x64 CONTEXT: 1232 bytes, 16-byte aligned; ContextFlags at 48, Rsp at 152, Rip at 248.
    private const int ContextSize = 1232;
    private const int ContextFlagsOffset = 48, RspOffset = 152, RipOffset = 248;
    private const uint ContextFull = 0x10000B; // CONTEXT_AMD64 | CONTROL | INTEGER | FLOATING_POINT

    private const uint ThreadAccess = 0x0002 | 0x0008 | 0x0040; // SUSPEND_RESUME | GET_CONTEXT | QUERY_INFORMATION

    public static uint CurrentNativeId() => GetCurrentThreadId();

    /// <summary>CPU time the thread has used (100 ns units), or -1.</summary>
    public static long CpuTime(uint threadId)
    {
        var handle = OpenThread(ThreadAccess, false, threadId);
        if (handle == 0) return -1;
        try
        {
            return GetThreadTimes(handle, out _, out _, out var kernel, out var user) ? kernel + user : -1;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>"user32!SendMessageW+0x5a &lt;- …", innermost first, or why it could not be taken.</summary>
    public static string Capture(uint threadId)
    {
        if (!Environment.Is64BitProcess) return "stack: only on x64";
        var handle = OpenThread(ThreadAccess, false, threadId);
        if (handle == 0) return $"stack: OpenThread failed, error {Marshal.GetLastPInvokeError()}";
        var frames = stackalloc ulong[MaxFrames];
        var count = 0;
        uint suspendedBefore;
        ulong topRsp = 0;
        var context = (byte*)NativeMemory.AlignedAlloc(ContextSize, 16);
        try
        {
            new Span<byte>(context, ContextSize).Clear();
            *(uint*)(context + ContextFlagsOffset) = ContextFull;
            // The previous suspend count: above 0, something else (the system, a debugger,
            // a security program) had stopped the thread, rather than it waiting on its own.
            suspendedBefore = SuspendThread(handle);
            if (suspendedBefore == uint.MaxValue) return "stack: SuspendThread failed";
            try
            {
                if (!GetThreadContext(handle, context)) return "stack: GetThreadContext failed";
                topRsp = *(ulong*)(context + RspOffset);
                while (count < MaxFrames)
                {
                    var rip = *(ulong*)(context + RipOffset);
                    if (rip == 0) break;
                    frames[count++] = rip;
                    var function = RtlLookupFunctionEntry(rip, out var imageBase, 0);
                    if (function == 0)
                    {
                        // A leaf function: the return address is right at the stack pointer.
                        var rsp = *(ulong*)(context + RspOffset);
                        if (rsp == 0) break;
                        *(ulong*)(context + RipOffset) = *(ulong*)rsp;
                        *(ulong*)(context + RspOffset) = rsp + 8;
                    }
                    else
                    {
                        RtlVirtualUnwind(0, imageBase, rip, function, context, out _, out _, 0);
                    }
                }
            }
            finally
            {
                ResumeThread(handle);
            }
        }
        finally
        {
            NativeMemory.AlignedFree(context);
            CloseHandle(handle);
        }

        var text = new StringBuilder($"suspended by others: {suspendedBefore}; ");
        // Waiting on a file (opening it, or reading what it is): which one. The thread is still
        // inside the call, so its stack still holds the path it passed.
        if (count > 0 && Describe(frames[0]) is var top && top.Contains("File", StringComparison.Ordinal))
            text.Append($"file: {FindPathOnStack(topRsp) ?? "not found on the stack"}; ");
        text.Append("stack: ");
        for (var i = 0; i < count; i++)
        {
            if (i > 0) text.Append(" <- ");
            text.Append(Describe(frames[i]));
        }
        return text.ToString();
    }

    /// <summary>
    /// Looks through the top of a waiting thread's stack for a pointer to a file path ("\??\C:\…"
    /// as the system passes it, or "C:\…"). All memory is read with ReadProcessMemory, which fails
    /// on a bad address instead of crashing.
    /// </summary>
    private static string? FindPathOnStack(ulong rsp)
    {
        const int StackBytes = 16 * 1024;
        const int PathBytes = 1040; // 520 characters
        if (rsp == 0) return null;
        var process = GetCurrentProcess();
        // Page by page: the stack may end before 16 KB, and a read across its end fails as a whole.
        var stack = new byte[StackBytes];
        var page = new byte[4096];
        var stackRead = 0;
        while (stackRead < StackBytes &&
               ReadProcessMemory(process, (nint)(rsp + (ulong)stackRead), page, page.Length, out var got) && got > 0)
        {
            Array.Copy(page, 0, stack, stackRead, (int)got);
            stackRead += (int)got;
        }
        if (stackRead < 8) return null;

        var target = new byte[PathBytes];
        string? dosPath = null;
        for (var offset = 0; offset + 8 <= stackRead; offset += 8)
        {
            var value = BitConverter.ToUInt64(stack, offset);
            if (value < 0x10000 || value > 0x7FFF_FFFF_FFFF) continue;
            if (!ReadProcessMemory(process, (nint)value, target, 16, out var got) || got < 16) continue;
            var start = new string(MemoryMarshal.Cast<byte, char>(target.AsSpan(0, 16)));
            var ntPath = start.StartsWith(@"\??\", StringComparison.Ordinal);
            var driveLetter = char.IsAsciiLetter(start[0]) && start[1] == ':' && start[2] == '\\';
            if (!ntPath && !driveLetter && !start.StartsWith(@"\\", StringComparison.Ordinal)) continue;
            if (!ReadProcessMemory(process, (nint)value, target, PathBytes, out got) &&
                !ReadProcessMemory(process, (nint)value, target, 256, out got)) continue;
            var chars = MemoryMarshal.Cast<byte, char>(target.AsSpan(0, (int)got & ~1));
            var end = chars.IndexOf('\0');
            var path = new string(end >= 0 ? chars[..end] : chars);
            if (path.Length < 4 || path.Any(c => c < ' ')) continue;
            if (ntPath) return path;
            dosPath ??= path;
        }
        return dosPath;
    }

    /// <summary>"module!NearestExport+0x12", "module+0x1234" or "?0x7ff…" (JIT-compiled code).</summary>
    private static string Describe(ulong address)
    {
        const uint FromAddress = 0x4, UnchangedRefCount = 0x2;
        if (!GetModuleHandleExW(FromAddress | UnchangedRefCount, (nint)address, out var module) || module == 0)
            return $"?0x{address:x}";
        var name = ModuleName(module);
        try
        {
            if (NearestExport((byte*)module, address - (ulong)module) is var (export, offset))
                return $"{name}!{export}+0x{offset:x}";
        }
        catch (Exception)
        {
            // A module with an unusual layout: its name and offset still help.
        }
        return $"{name}+0x{address - (ulong)module:x}";
    }

    private static string ModuleName(nint module)
    {
        var buffer = stackalloc char[520];
        var length = GetModuleFileNameW(module, buffer, 520);
        var path = new string(buffer, 0, (int)length);
        return Path.GetFileNameWithoutExtension(path);
    }

    /// <summary>The exported function at or just below <paramref name="rva"/>, from the export table.</summary>
    private static (string Name, ulong Offset)? NearestExport(byte* image, ulong rva)
    {
        var nt = image + *(int*)(image + 0x3C);
        if (*(uint*)nt != 0x4550) return null; // "PE\0\0"
        var exportRva = *(uint*)(nt + 0x88);   // OptionalHeader64.DataDirectory[0]
        if (exportRva == 0) return null;
        var exports = image + exportRva;
        var names = *(uint*)(exports + 0x18);
        var functions = (uint*)(image + *(uint*)(exports + 0x1C));
        var nameRvas = (uint*)(image + *(uint*)(exports + 0x20));
        var ordinals = (ushort*)(image + *(uint*)(exports + 0x24));
        uint best = 0;
        var bestName = -1;
        for (var i = 0; i < names; i++)
        {
            var functionRva = functions[ordinals[i]];
            if (functionRva <= rva && functionRva > best)
            {
                best = functionRva;
                bestName = i;
            }
        }
        if (bestName < 0) return null;
        return (Marshal.PtrToStringAnsi((nint)(image + nameRvas[bestName])) ?? "?", rva - best);
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReadProcessMemory(nint process, nint address, [Out] byte[] buffer, nint size, out nint read);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenThread(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint threadId);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("kernel32.dll")]
    private static partial uint SuspendThread(nint thread);

    [LibraryImport("kernel32.dll")]
    private static partial uint ResumeThread(nint thread);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetThreadContext(nint thread, void* context);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetThreadTimes(nint thread, out long creation, out long exit, out long kernel, out long user);

    [LibraryImport("ntdll.dll")]
    private static partial nint RtlLookupFunctionEntry(ulong controlPc, out ulong imageBase, nint history);

    [LibraryImport("ntdll.dll")]
    private static partial nint RtlVirtualUnwind(uint handlerType, ulong imageBase, ulong controlPc, nint functionEntry,
        void* context, out nint handlerData, out ulong establisherFrame, nint contextPointers);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetModuleHandleExW(uint flags, nint address, out nint module);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetModuleFileNameW(nint module, char* buffer, uint size);
}
