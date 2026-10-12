using System.Net;
using System.Net.Http;
using System.Text.Json;
using DTranslate.Translation;
using DTranslate.Util;
using DTranslate.Localization;

namespace DTranslate.Dictionaries;

/// <summary>
/// The English Wiktionary through its REST endpoint, which gives definitions as JSON for words of
/// any language. Definitions are always in English; there are no alternative translations.
/// </summary>
/// <remarks>
/// Only the English edition: the other editions have no such endpoint, only article HTML laid out
/// differently in each language.
/// </remarks>
internal sealed class WiktionaryDictionary : IWordDictionary
{
    public const string Endpoint = "https://en.wiktionary.org/api/rest_v1/page/definition/";
    public const int MaxDefinitions = 3;
    public const int MaxGroups = 4;

    public string Name => "Wiktionary";

    public async Task<DictionaryResult> LookupAsync(string word, string? source, string target, CancellationToken ct)
    {
        var language = source is null ? GuessLanguage(word) : Languages.Base(source);
        var result = await FetchAsync(word, language, target, ct);
        // Titles are case-sensitive: «Location» at the start of a sentence is the German noun.
        if (result.IsEmpty && word.Any(char.IsUpper))
            result = await FetchAsync(word.ToLowerInvariant(), language, target, ct) with { Word = word };
        return result;
    }

    private async Task<DictionaryResult> FetchAsync(string word, string? language, string target, CancellationToken ct)
    {
        string json;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint + Uri.EscapeDataString(word));
            // Wikimedia asks clients to name themselves instead of posing as a browser.
            request.Headers.UserAgent.Clear();
            request.Headers.UserAgent.ParseAdd($"DTranslate/{AppVersion.Current} (Windows desktop translator)");
            using var response = await Http.Client.SendAsync(request, ct);
            // No article: an answer, just an empty one.
            if (response.StatusCode == HttpStatusCode.NotFound) return DictionaryResult.Empty(word, language, target);
            response.EnsureSuccessStatusCode();
            json = await response.Content.ReadAsStringAsync(ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw Http.NetworkError(Name, e);
        }
        return Parse(json, word, language, target);
    }

    /// <summary>Without a detected language: Russian for Cyrillic, English for Latin script.</summary>
    private static string? GuessLanguage(string word) =>
        DirectionResolver.LooksLike(word, "ru") ? "ru" : DirectionResolver.LooksLike(word, "en") ? "en" : null;

    /// <summary>
    /// <c>{"en":[{"partOfSpeech":"Noun","language":"English","definitions":[{"definition":"html",
    /// "parsedExamples":[{"example":"html"}],"examples":["html"]}]}],"fr":[…]}</c>, keyed by language.
    /// The same part of speech can come several times (one per etymology); they are merged.
    /// </summary>
    internal static DictionaryResult Parse(string json, string word, string? language, string target)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new TranslationException(Loc.T("error.unexpectedFormat", "Wiktionary"));

            JsonElement entries = default;
            var found = language is not null && root.TryGetProperty(Languages.Base(language), out entries) &&
                        entries.ValueKind == JsonValueKind.Array;
            if (!found) return DictionaryResult.Empty(word, language, target);

            var groups = new List<(string Pos, List<DictionaryDefinition> Definitions)>();
            foreach (var entry in entries.EnumerateArray())
            {
                var pos = DictionaryText.PartOfSpeech(Field(entry, "partOfSpeech"));
                var index = groups.FindIndex(g => g.Pos == pos);
                if (index < 0)
                {
                    if (groups.Count == MaxGroups) continue;
                    groups.Add((pos, []));
                    index = groups.Count - 1;
                }
                var definitions = groups[index].Definitions;
                if (!entry.TryGetProperty("definitions", out var list) || list.ValueKind != JsonValueKind.Array) continue;
                foreach (var definition in list.EnumerateArray())
                {
                    if (definitions.Count == MaxDefinitions) break;
                    // Category labels alone («(countable)») come as definitions with no text.
                    var text = DictionaryText.StripTags(Field(definition, "definition") ?? "");
                    if (text.Length == 0) continue;
                    definitions.Add(new DictionaryDefinition(text, Example(definition)));
                }
            }

            var result = groups.Where(g => g.Definitions.Count > 0)
                .Select(g => new DefinitionGroup(g.Pos, g.Definitions))
                .ToList();
            return new DictionaryResult(word, language, target, [], result, []);
        }
        catch (JsonException e)
        {
            throw new TranslationException(Loc.T("error.badResponse", "Wiktionary"), e);
        }
    }

    private static string? Example(JsonElement definition)
    {
        if (definition.TryGetProperty("parsedExamples", out var parsed) && parsed.ValueKind == JsonValueKind.Array)
        {
            foreach (var example in parsed.EnumerateArray())
                if (Field(example, "example") is { } text && DictionaryText.StripTags(text) is { Length: > 0 } clean)
                    return clean;
        }
        if (definition.TryGetProperty("examples", out var examples) && examples.ValueKind == JsonValueKind.Array)
        {
            foreach (var example in examples.EnumerateArray())
                if (example.ValueKind == JsonValueKind.String && DictionaryText.StripTags(example.GetString()!) is { Length: > 0 } clean)
                    return clean;
        }
        return null;
    }

    private static string? Field(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
