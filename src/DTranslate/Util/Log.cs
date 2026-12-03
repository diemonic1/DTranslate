using System.Diagnostics;

namespace DTranslate.Util;

/// <summary>
/// Diagnostic log. Off by default; turned on by the setting «Вести лог рядом с exe»
/// (<c>dtranslate.log</c> next to DTranslate.exe) or by starting with <c>--log</c>
/// (<c>dtranslate.log</c> in %LOCALAPPDATA%\DTranslate). Never logs the text being translated.
/// </summary>
internal static class Log
{
    public const string FileName = "dtranslate.log";

    /// <summary>A longer log is moved to <c>dtranslate.old.log</c> and started afresh.</summary>
    private const long MaxSize = 10 * 1024 * 1024;

    private static readonly object Gate = new();
    private static string? _path;

    public static bool IsEnabled => _path is not null;

    /// <summary>Where the log is written, or null when it is off.</summary>
    public static string? FilePath => _path;

    /// <summary>The folder of DTranslate.exe, where the setting puts the log.</summary>
    public static string ExeDirectory =>
        Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;

    public static void Enable(string directory)
    {
        var path = Path.Combine(directory, FileName);
        if (_path == path) return;
        _path = path;
        Info($"---- Log started: DTranslate {AppVersion.Current}, {Environment.ProcessPath}, " +
             $"Windows {Environment.OSVersion.Version}, up {FormatUptime()}");
    }

    public static void Disable()
    {
        if (_path is null) return;
        Info("---- Log stopped");
        _path = null;
    }

    public static void Info(string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.CurrentManagedThreadId,2}] {message}";
        Debug.WriteLine(line);
        var path = _path;
        if (path is null) return;
        lock (Gate)
        {
            try
            {
                var file = new FileInfo(path);
                if (file.Exists && file.Length > MaxSize)
                    File.Move(path, Path.ChangeExtension(path, ".old.log"), overwrite: true);
                File.AppendAllText(path, line + Environment.NewLine);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// The exception with the whole chain of its causes: "The SSL connection could not be
    /// established" says nothing until the inner one says why.
    /// </summary>
    public static void Error(string message, Exception exception)
    {
        var text = new System.Text.StringBuilder($"{message}: {Describe(exception)}");
        var depth = 0;
        for (var inner = exception.InnerException; inner is not null && depth < 8; inner = inner.InnerException, depth++)
            text.Append(" <- ").Append(Describe(inner));
        Info(text.ToString());
    }

    private static string Describe(Exception e)
    {
        var code = e switch
        {
            System.Net.Sockets.SocketException s => $" [socket error {s.SocketErrorCode}]",
            System.ComponentModel.Win32Exception w => $" [0x{w.NativeErrorCode:X8}]",
            // COR_E_EXCEPTION and COR_E_SYSTEM are the generic defaults: they say nothing.
            _ when e.HResult is not 0 and not unchecked((int)0x80131500) and not unchecked((int)0x80131501) => $" [HRESULT 0x{e.HResult:X8}]",
            _ => "",
        };
        return $"{e.GetType().Name}: {e.Message}{code}";
    }

    /// <summary>The wall-clock time of a <see cref="Environment.TickCount"/> value, e.g. a message's post time.</summary>
    public static DateTime FromTicks(int tickCount) => DateTime.Now.AddMilliseconds(tickCount - Environment.TickCount);

    public static string Time(DateTime time) => time.ToString("yyyy-MM-dd HH:mm:ss.fff");

    /// <summary>"notepad (1234)" for a window, for the log.</summary>
    public static string Window(nint hwnd)
    {
        if (hwnd == 0) return "none";
        if (!IsEnabled) return $"0x{hwnd:X}"; // looking up the process costs time; only for the log
        try
        {
            Native.Win32.GetWindowThreadProcessId(hwnd, out var pid);
            using var process = Process.GetProcessById((int)pid);
            return $"{process.ProcessName} ({pid}, 0x{hwnd:X})";
        }
        catch (Exception)
        {
            return $"0x{hwnd:X}";
        }
    }

    /// <summary>How long Windows has been running, e.g. "0:01:23".</summary>
    public static string FormatUptime() => TimeSpan.FromMilliseconds(Environment.TickCount64).ToString(@"d\.hh\:mm\:ss");
}
