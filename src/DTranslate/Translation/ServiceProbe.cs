using System.Diagnostics;
using System.Net.Http;
using System.Net.Sockets;

namespace DTranslate.Translation;

public enum ProbeStatus
{
    Waiting,
    Ok,
    NotResponding,
    WrongTranslation,
}

public sealed record ProbeResult(ProbeStatus Status, long Milliseconds = 0)
{
    public static readonly ProbeResult Waiting = new(ProbeStatus.Waiting);

    /// <summary>The line shown under the service name.</summary>
    public string Text => Status switch
    {
        ProbeStatus.Ok => $"Время ответа: {Milliseconds} мс",
        ProbeStatus.NotResponding => "Сервис не отвечает",
        ProbeStatus.WrongTranslation => "Ошибка перевода",
        _ => "Ожидание ответа…",
    };
}

/// <summary>
/// Measures how fast a translator answers: "привет" with the source language detected, into
/// English. Only a correct answer counts; a wrong one or a server error is a translation error.
/// </summary>
internal static class ServiceProbe
{
    public const string Word = "привет";
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>English translations of "привет" that count as correct.</summary>
    private static readonly HashSet<string> Expected = new(StringComparer.OrdinalIgnoreCase)
    {
        "hi", "hello", "hey", "hiya", "howdy", "greetings", "hallo", "hullo",
        "hi there", "hello there", "hey there",
    };

    public static async Task<ProbeResult> ProbeAsync(ITranslator translator)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        var watch = Stopwatch.StartNew();
        try
        {
            var result = await translator.TranslateAsync(Word, null, "en", timeout.Token);
            watch.Stop();
            return IsExpected(result.Text)
                ? new ProbeResult(ProbeStatus.Ok, watch.ElapsedMilliseconds)
                : new ProbeResult(ProbeStatus.WrongTranslation);
        }
        catch (Exception e) when (timeout.IsCancellationRequested || IsNoConnection(e))
        {
            return new ProbeResult(ProbeStatus.NotResponding);
        }
        catch (Exception)
        {
            return new ProbeResult(ProbeStatus.WrongTranslation);
        }
    }

    internal static bool IsExpected(string translation) =>
        Expected.Contains(translation.Trim().Trim('!', '.', ',', '?', '¡', '"', '\'', ' ').Trim());

    /// <summary>The request never got an answer: no network, refused or dropped connection.</summary>
    private static bool IsNoConnection(Exception e)
    {
        for (var inner = e; inner is not null; inner = inner.InnerException)
        {
            if (inner is SocketException or TimeoutException) return true;
            if (inner is HttpRequestException { StatusCode: null, InnerException: null }) return true;
        }
        return false;
    }
}
