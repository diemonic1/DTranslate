using System.Net.Http;
using System.Text;
using System.Text.Json;
using DTranslate.Translation;
using DTranslate.Localization;

namespace DTranslate.Dictionaries;

/// <summary>
/// Reverso Context through the keyless endpoint of its browser extension: translations of a word,
/// each with sentences from real bilingual texts. It gives no definitions.
/// </summary>
internal sealed class ReversoDictionary : IWordDictionary
{
    public const string Endpoint = "https://cps.reverso.net/api2/TranslateWord";
    public const int MaxTerms = 8;
    public const int MaxExamples = 3;

    /// <summary>Languages Reverso pairs with each other (checked against the endpoint).</summary>
    private static readonly HashSet<string> Supported =
        ["en", "fr", "de", "es", "it", "ru", "pt", "nl", "pl", "ja", "zh", "he", "ar", "tr", "ro"];

    public string Name => "Reverso";

    public async Task<DictionaryResult> LookupAsync(string word, string? source, string target, CancellationToken ct)
    {
        source ??= GuessSource(word);
        if (source is null || !IsSupported(source) || !IsSupported(target) || Languages.Same(source, target))
            return DictionaryResult.Empty(word, source, target);

        var body = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["source"] = word,
            ["word"] = word,
            ["direction"] = $"{Code(source)}-{Code(target)}",
            ["wordPos"] = "0",
            ["pageUrl"] = "0",
            ["pageTitle"] = "0",
            ["reversoPage"] = "null",
            ["deviceId"] = "0",
            ["uiLang"] = "en",
            ["origin"] = "chromeextension",
            ["accessToken"] = "",
            ["appId"] = "0",
        });
        string json;
        try
        {
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await Http.Client.PostAsync(Endpoint, content, ct);
            response.EnsureSuccessStatusCode();
            json = await response.Content.ReadAsStringAsync(ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw Http.NetworkError(Name, e);
        }
        return Parse(json, word, source, target);
    }

    public static bool IsSupported(string language) => Supported.Contains(Code(language));

    private static string Code(string language) => Languages.Base(language) switch
    {
        "iw" => "he",
        var other => other,
    };

    /// <summary>Without a detected language: Russian for Cyrillic, English for Latin script.</summary>
    private static string? GuessSource(string word) =>
        DirectionResolver.LooksLike(word, "ru") ? "ru" : DirectionResolver.LooksLike(word, "en") ? "en" : null;

    /// <summary>
    /// <c>{"success":true,"sources":[{"translations":[{"translation","pos","contexts":[{"source","target"}]}]}]}</c>;
    /// an error is <c>{"success":false,"message":"…"}</c>.
    /// </summary>
    internal static DictionaryResult Parse(string json, string word, string source, string target)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new TranslationException(Loc.T("error.unexpectedFormat", "Reverso"));
            if (root.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.False)
            {
                var message = root.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
                throw new TranslationException(Loc.T("error.serviceMessage", "Reverso", message ?? Loc.T("error.serverGeneric")));
            }

            // Grouped by part of speech in the order Reverso ranks them; the same word once.
            var groups = new List<(string Pos, List<DictionaryTerm> Terms)>();
            var seen = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
            var examples = new List<UsageExample>();
            var total = 0;
            if (root.TryGetProperty("sources", out var sources) && sources.ValueKind == JsonValueKind.Array)
            {
                foreach (var src in sources.EnumerateArray())
                {
                    if (!src.TryGetProperty("translations", out var translations) || translations.ValueKind != JsonValueKind.Array) continue;
                    foreach (var translation in translations.EnumerateArray())
                    {
                        var text = translation.TryGetProperty("translation", out var t) && t.ValueKind == JsonValueKind.String
                            ? DictionaryText.StripTags(t.GetString()!) : "";
                        // "..." stands for "more" in the extension.
                        if (text.Length == 0 || text.Trim('.').Length == 0 || !seen.Add(text)) continue;

                        if (total < MaxTerms)
                        {
                            var pos = DictionaryText.PartOfSpeech(translation.TryGetProperty("pos", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null);
                            var group = groups.FindIndex(g => g.Pos == pos);
                            if (group < 0) groups.Add((pos, [new DictionaryTerm(text, [])]));
                            else groups[group].Terms.Add(new DictionaryTerm(text, []));
                            total++;
                        }

                        // One sentence per translation, so the examples show different meanings.
                        if (examples.Count < MaxExamples &&
                            translation.TryGetProperty("contexts", out var contexts) && contexts.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var context in contexts.EnumerateArray())
                            {
                                var original = Field(context, "source");
                                var translated = Field(context, "target");
                                if (original.Length == 0) continue;
                                examples.Add(new UsageExample(original, translated.Length == 0 ? null : translated));
                                break;
                            }
                        }
                    }
                }
            }

            return new DictionaryResult(word, source, target,
                groups.Select(g => new DictionaryGroup(g.Pos, g.Terms)).ToList(), [], examples);
        }
        catch (JsonException e)
        {
            throw new TranslationException(Loc.T("error.badResponse", "Reverso"), e);
        }
    }

    private static string Field(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? DictionaryText.StripTags(value.GetString()!)
            : "";
}
