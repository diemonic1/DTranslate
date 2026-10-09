using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using DTranslate.Util;

namespace DTranslate.Translation;

/// <summary>
/// DeepL: the official API when a key is configured, otherwise the free web endpoint the
/// DeepL site itself uses. A rejected key falls back to the web endpoint for the rest of the session.
/// </summary>
internal sealed class DeepLTranslator(Func<string> apiKey) : ITranslator
{
    public const string WebEndpoint = "https://oneshot-free.www.deepl.com/v1/translate";
    private const int MaxWebChars = 5000;
    private static readonly TimeSpan WebInterval = TimeSpan.FromSeconds(1.5);

    private readonly SemaphoreSlim _webGate = new(1, 1);
    private DateTime _lastWebRequest = DateTime.MinValue;
    private string? _rejectedKey;

    public string Name => "DeepL";

    /// <summary>Raised once when DeepL rejects the configured key.</summary>
    public event Action? KeyRejected;

    public async Task<TranslationResult> TranslateAsync(string text, string? source, string target, CancellationToken ct)
    {
        var key = apiKey().Trim();
        if (key.Length > 0 && key != _rejectedKey)
        {
            try
            {
                return await TranslateOfficialAsync(text, source, target, key, ct);
            }
            catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            {
                Log.Info("DeepL rejected the API key, switching to the web endpoint");
                _rejectedKey = key;
                KeyRejected?.Invoke();
            }
            catch (HttpRequestException e) when (e.StatusCode == (HttpStatusCode)456)
            {
                throw new TranslationException("DeepL: исчерпан лимит символов API-ключа.", e);
            }
            catch (Exception e) when (e is not TranslationException && (e is not OperationCanceledException || !ct.IsCancellationRequested))
            {
                throw Http.NetworkError(Name, e);
            }
        }

        try
        {
            var parts = new List<TranslationResult>();
            foreach (var chunk in Split(text)) parts.Add(await TranslateWebAsync(chunk, source, target, ct));
            return new TranslationResult(string.Concat(parts.Select(p => p.Text)), parts.FirstOrDefault()?.DetectedLanguage);
        }
        catch (Exception e) when (e is not TranslationException && (e is not OperationCanceledException || !ct.IsCancellationRequested))
        {
            throw Http.NetworkError(Name, e);
        }
    }

    private static async Task<TranslationResult> TranslateOfficialAsync(string text, string? source, string target, string key, CancellationToken ct)
    {
        var baseUrl = key.EndsWith(":fx", StringComparison.OrdinalIgnoreCase) ? "https://api-free.deepl.com" : "https://api.deepl.com";
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/v2/translate")
        {
            Content = JsonBody(text, source is null ? null : ToApiSource(source), ToApiTarget(target)),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("DeepL-Auth-Key", key);
        using var response = await Http.Client.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync(ct));
    }

    private async Task<TranslationResult> TranslateWebAsync(string text, string? source, string target, CancellationToken ct)
    {
        await _webGate.WaitAsync(ct);
        try
        {
            // The free endpoint rate-limits bursts; keep requests a little apart.
            var wait = _lastWebRequest + WebInterval - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);

            using var request = new HttpRequestMessage(HttpMethod.Post, WebEndpoint)
            {
                Content = JsonBody(text, source is null ? null : Languages.Base(source), Languages.Base(target)),
            };
            request.Headers.TryAddWithoutValidation("Authorization", "None");
            using var response = await Http.Client.SendAsync(request, ct);
            _lastWebRequest = DateTime.UtcNow;
            var body = await response.Content.ReadAsStringAsync(ct);

            if (response.StatusCode == HttpStatusCode.TooManyRequests ||
                body.Contains("Too many requests", StringComparison.OrdinalIgnoreCase) ||
                body.Contains("\"code\":1042911", StringComparison.Ordinal))
            {
                throw new TranslationException(
                    "DeepL: бесплатный доступ временно ограничен. Повторите позже или укажите API-ключ в настройках.");
            }
            response.EnsureSuccessStatusCode();
            return Parse(body);
        }
        finally
        {
            _webGate.Release();
        }
    }

    private static StringContent JsonBody(string text, string? source, string target)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("text");
            writer.WriteStringValue(text);
            writer.WriteEndArray();
            writer.WriteString("target_lang", target);
            if (source is not null) writer.WriteString("source_lang", source);
            writer.WriteEndObject();
        }
        return new StringContent(Encoding.UTF8.GetString(stream.ToArray()), Encoding.UTF8, "application/json");
    }

    /// <summary><c>{"translations":[{"detected_source_language":"EN","text":"…"}]}</c></summary>
    internal static TranslationResult Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.TryGetProperty("translations", out var translations) &&
                translations.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in translations.EnumerateArray())
                {
                    var text = item.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                    if (string.IsNullOrEmpty(text)) continue;
                    var detected = item.TryGetProperty("detected_source_language", out var d) && d.ValueKind == JsonValueKind.String
                        ? d.GetString()?.ToLowerInvariant()
                        : null;
                    return new TranslationResult(text, detected);
                }
            }
        }
        catch (JsonException e)
        {
            throw new TranslationException("DeepL: не удалось разобрать ответ сервера.", e);
        }
        throw new TranslationException("DeepL: пустой ответ сервера.");
    }

    private static string ToApiSource(string code) => Languages.Base(code).ToUpperInvariant();

    private static string ToApiTarget(string code) => Languages.Base(code) switch
    {
        "en" => "EN-US",
        "pt" => "PT-BR",
        "zh" => "ZH-HANS",
        var other => other.ToUpperInvariant(),
    };

    /// <summary>Splits long text for the web endpoint, preferring whitespace boundaries.</summary>
    internal static IEnumerable<string> Split(string text)
    {
        var start = 0;
        while (start < text.Length)
        {
            var end = Math.Min(start + MaxWebChars, text.Length);
            if (end < text.Length)
            {
                if (char.IsHighSurrogate(text[end - 1])) end--;
                for (var i = end - 1; i > start + MaxWebChars / 2; i--)
                {
                    if (char.IsWhiteSpace(text[i]))
                    {
                        end = i + 1;
                        break;
                    }
                }
            }
            yield return text[start..end];
            start = end;
        }
    }
}
