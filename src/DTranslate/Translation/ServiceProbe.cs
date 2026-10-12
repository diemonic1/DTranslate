using System.Diagnostics;
using System.Net.Http;
using System.Net.Sockets;
using DTranslate.Localization;

namespace DTranslate.Translation;

public enum ProbeStatus
{
    Waiting,
    Ok,
    NotResponding,
    WrongTranslation,

    /// <summary>The service answered with an error.</summary>
    Error,
}

public sealed record ProbeResult(ProbeStatus Status, long Milliseconds = 0)
{
    public static readonly ProbeResult Waiting = new(ProbeStatus.Waiting);

    /// <summary>The line shown under the service name, in the interface language.</summary>
    public string Text => Status switch
    {
        ProbeStatus.Ok => Loc.T("probe.ok", Milliseconds),
        ProbeStatus.NotResponding => Loc.T("probe.notResponding"),
        ProbeStatus.WrongTranslation => Loc.T("probe.wrongTranslation"),
        ProbeStatus.Error => Loc.T("probe.error"),
        _ => Loc.T("probe.waiting"),
    };
}

/// <summary>
/// Measures how fast a service answers. A translator gets "привет" with the source language
/// detected, into English, and only a correct answer counts; a wrong one or a server error is a
/// translation error. A dictionary looks "привет" up from Russian into English, and any answer
/// that is not an error counts, whatever it contains.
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

    public static async Task<ProbeResult> ProbeAsync(Dictionaries.IWordDictionary dictionary)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        var watch = Stopwatch.StartNew();
        try
        {
            await dictionary.LookupAsync(Word, "ru", "en", timeout.Token);
            watch.Stop();
            return new ProbeResult(ProbeStatus.Ok, watch.ElapsedMilliseconds);
        }
        catch (Exception e) when (timeout.IsCancellationRequested || IsNoConnection(e))
        {
            return new ProbeResult(ProbeStatus.NotResponding);
        }
        catch (Exception)
        {
            return new ProbeResult(ProbeStatus.Error);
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
