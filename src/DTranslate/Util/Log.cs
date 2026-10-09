using System.Diagnostics;

namespace DTranslate.Util;

/// <summary>
/// Diagnostic log. Off by default; started with <c>--log</c> it writes <c>dtranslate.log</c>
/// next to the settings file. Never logs the text being translated.
/// </summary>
internal static class Log
{
    private static readonly object Gate = new();
    private static string? _path;

    public static void Enable(string directory) => _path = Path.Combine(directory, "dtranslate.log");

    public static void Info(string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} {message}";
        Debug.WriteLine(line);
        if (_path is null) return;
        lock (Gate)
        {
            try { File.AppendAllText(_path, line + Environment.NewLine); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public static void Error(string message, Exception exception) =>
        Info($"{message}: {exception.GetType().Name}: {exception.Message}");
}
