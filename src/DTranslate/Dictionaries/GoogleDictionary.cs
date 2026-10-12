using System.Net.Http;
using System.Text.Json;
using DTranslate.Translation;
using DTranslate.Localization;

namespace DTranslate.Dictionaries;

/// <summary>
/// Google's dictionary: the same keyless <c>translate_a/single</c> endpoint as
/// <see cref="GoogleTranslator"/>, asking also for alternative translations (<c>bd</c>),
/// definitions (<c>md</c>) and examples (<c>ex</c>).
/// </summary>
internal sealed class GoogleDictionary : IWordDictionary
{
    public const int MaxTerms = 8;
    public const int MaxDefinitions = 3;
    public const int MaxExamples = 2;

    public string Name => "Google";

    public async Task<DictionaryResult> LookupAsync(string word, string? source, string target, CancellationToken ct)
    {
        // An explicit source matters: on its own a word is often taken for a related language.
        var sl = source is null ? "auto" : GoogleTranslator.ToGoogleCode(source);
        var tl = GoogleTranslator.ToGoogleCode(target);
        var url = $"{GoogleTranslator.PrimaryHost}translate_a/single?client={GoogleTranslator.ClientId}" +
                  $"&ie=UTF-8&oe=UTF-8&dj=1&dt=t&dt=bd&dt=md&dt=ex&sl={sl}&tl={tl}";
        string json;
        try
        {
            using var content = new FormUrlEncodedContent([new KeyValuePair<string, string>("q", word)]);
            using var response = await Http.Client.PostAsync(url, content, ct);
            response.EnsureSuccessStatusCode();
            json = await response.Content.ReadAsStringAsync(ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw Http.NetworkError(Name, e);
        }
        return Parse(json, word, source, target);
    }

    /// <summary>
    /// <c>{"dict":[{"pos","entry":[{"word","reverse_translation":[]}]}],
    /// "definitions":[{"pos","entry":[{"gloss","example"}]}], "examples":{"example":[{"text"}]}, "src"}</c>
    /// </summary>
    internal static DictionaryResult Parse(string json, string word, string? source, string target)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new TranslationException(Loc.T("error.unexpectedFormat", "Google"));

            var src = String(root, "src") ?? source;

            var groups = new List<DictionaryGroup>();
            foreach (var dict in Array(root, "dict"))
            {
                var terms = Array(dict, "entry")
                    .Select(entry => (Word: String(entry, "word"), Reverse: Array(entry, "reverse_translation")))
                    .Where(t => !string.IsNullOrWhiteSpace(t.Word))
                    .Select(t => new DictionaryTerm(t.Word!, t.Reverse
                        .Where(r => r.ValueKind == JsonValueKind.String)
                        .Select(r => r.GetString()!)
                        .Where(r => r.Length > 0)
                        .ToList()))
                    .Take(MaxTerms)
                    .ToList();
                if (terms.Count > 0) groups.Add(new DictionaryGroup(DictionaryText.PartOfSpeech(String(dict, "pos")), terms));
            }

            var definitions = new List<DefinitionGroup>();
            var shownExamples = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
            foreach (var group in Array(root, "definitions"))
            {
                var entries = Array(group, "entry")
                    .Select(entry => (Gloss: String(entry, "gloss"), Example: String(entry, "example")))
                    .Where(d => !string.IsNullOrWhiteSpace(d.Gloss))
                    .Take(MaxDefinitions)
                    .Select(d => new DictionaryDefinition(d.Gloss!.Trim(), string.IsNullOrWhiteSpace(d.Example) ? null : d.Example.Trim()))
                    .ToList();
                foreach (var entry in entries)
                    if (entry.Example is not null) shownExamples.Add(entry.Example);
                if (entries.Count > 0) definitions.Add(new DefinitionGroup(DictionaryText.PartOfSpeech(String(group, "pos")), entries));
            }

            // The examples repeat those of the definitions; only the others are worth a line of their own.
            var examples = new List<UsageExample>();
            if (root.TryGetProperty("examples", out var exampleBlock) && exampleBlock.ValueKind == JsonValueKind.Object)
            {
                foreach (var example in Array(exampleBlock, "example"))
                {
                    var text = String(example, "text") is { } raw ? DictionaryText.StripTags(raw) : "";
                    if (text.Length == 0 || !shownExamples.Add(text)) continue;
                    examples.Add(new UsageExample(text, null));
                    if (examples.Count == MaxExamples) break;
                }
            }

            return new DictionaryResult(word, string.IsNullOrEmpty(src) ? null : src, target, groups, definitions, examples);
        }
        catch (JsonException e)
        {
            throw new TranslationException(Loc.T("error.badResponse", "Google"), e);
        }
    }

    private static string? String(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static IEnumerable<JsonElement> Array(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray()
            : [];
}
