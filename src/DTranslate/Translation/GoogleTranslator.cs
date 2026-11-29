using System.Text;
using System.Text.Json;
using DTranslate.Localization;

namespace DTranslate.Translation;

/// <summary>
/// Google Translate through its free, keyless endpoints (the same ones the old Kotlin plugin
/// used): <c>translate_a/single</c> first, <c>clients5…/translate_a/t</c> as a fallback.
/// </summary>
/// <remarks>
/// The client id is <c>dict-chrome-ex</c>, not <c>gtx</c>: Google answers <c>gtx</c> with 429 for
/// whole IP ranges. Text goes in a POST body so long selections do not hit URL length limits.
/// </remarks>
internal sealed class GoogleTranslator : ITranslator
{
    public const string PrimaryHost = "https://translate.googleapis.com/";
    internal const string ClientId = "dict-chrome-ex";
    private const string FallbackUrl = "https://clients5.google.com/translate_a/t";

    public string Name => "Google";

    public async Task<TranslationResult> TranslateAsync(string text, string? source, string target, CancellationToken ct)
    {
        var sl = source is null ? "auto" : ToGoogleCode(source);
        var tl = ToGoogleCode(target);
        try
        {
            var url = $"{PrimaryHost}translate_a/single?client={ClientId}&ie=UTF-8&oe=UTF-8&dj=1&dt=t&sl={sl}&tl={tl}";
            var json = await PostAsync(url, text, ct);
            return ParsePrimary(json);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            try
            {
                var url = $"{FallbackUrl}?client={ClientId}&dj=1&sl={sl}&tl={tl}";
                var json = await PostAsync(url, text, ct);
                return ParseFallback(json);
            }
            catch (TranslationException) { throw; }
            catch (Exception fallbackError) when (fallbackError is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                throw e as TranslationException ?? Http.NetworkError(Name, e);
            }
        }
    }

    private static async Task<string> PostAsync(string url, string text, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("q", text)]),
        };
        var watch = System.Diagnostics.Stopwatch.StartNew();
        // Headers only: the body is read below, timed, to tell waiting for the network from
        // the app's own slowness (once that took 7 s for a 1 KB body right after the headers).
        using var response = await Http.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        Util.Log.Info($"Google: headers at {watch.ElapsedMilliseconds} ms");
        response.EnsureSuccessStatusCode();
        var json = await Http.ReadBodyAsync(response, "Google", watch, ct);
        Util.Log.Info($"Google: body {json.Length} chars at {watch.ElapsedMilliseconds} ms");
        return json;
    }

    /// <summary><c>{"sentences":[{"trans":"…"},…],"src":"en"}</c></summary>
    internal static TranslationResult ParsePrimary(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var builder = new StringBuilder();
            if (root.TryGetProperty("sentences", out var sentences) && sentences.ValueKind == JsonValueKind.Array)
            {
                foreach (var sentence in sentences.EnumerateArray())
                {
                    if (sentence.TryGetProperty("trans", out var trans) && trans.ValueKind == JsonValueKind.String)
                        builder.Append(trans.GetString());
                }
            }
            if (builder.Length == 0) throw new TranslationException(Loc.T("error.emptyResponse", "Google"));

            string? src = root.TryGetProperty("src", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
            return new TranslationResult(builder.ToString(), string.IsNullOrEmpty(src) ? null : src);
        }
        catch (JsonException e)
        {
            throw new TranslationException(Loc.T("error.badResponse", "Google"), e);
        }
    }

    /// <summary>Two observed shapes: <c>[["перевод","en"]]</c> or <c>["перевод","en"]</c>.</summary>
    internal static TranslationResult ParseFallback(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0)
                throw new TranslationException(Loc.T("error.unexpectedFormat", "Google"));

            var fields = root[0].ValueKind == JsonValueKind.Array ? root[0] : root;
            var text = fields.GetArrayLength() > 0 && fields[0].ValueKind == JsonValueKind.String ? fields[0].GetString() : null;
            if (string.IsNullOrEmpty(text)) throw new TranslationException(Loc.T("error.emptyResponse", "Google"));

            var src = fields.GetArrayLength() > 1 && fields[1].ValueKind == JsonValueKind.String ? fields[1].GetString() : null;
            return new TranslationResult(text, src);
        }
        catch (JsonException e)
        {
            throw new TranslationException(Loc.T("error.badResponse", "Google"), e);
        }
    }

    internal static string ToGoogleCode(string code) => Languages.Base(code) switch
    {
        "zh" => "zh-CN",
        "nb" => "no",
        "he" => "iw",
        var other => other,
    };
}
