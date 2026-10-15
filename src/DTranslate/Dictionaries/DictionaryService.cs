using System.Diagnostics;
using DTranslate.Settings;
using DTranslate.Translation;
using DTranslate.Util;

namespace DTranslate.Dictionaries;

/// <summary>Looks single words up in whichever dictionary is chosen, remembering the last few answers.</summary>
internal sealed class DictionaryService
{
    public const int CacheCapacity = 20;

    private readonly GoogleDictionary _google = new();
    private readonly ReversoDictionary _reverso = new();
    private readonly WiktionaryDictionary _wiktionary = new();
    private readonly GoogleTranslator _translator = new();

    private sealed record Key(DictionaryKind Kind, string Word, string? Source, string Target, string Main);

    // Most recently used first.
    private readonly List<(Key Key, DictionaryResult Result)> _cache = new();

    public IWordDictionary Get(DictionaryKind kind) => kind switch
    {
        DictionaryKind.Reverso => _reverso,
        DictionaryKind.Wiktionary => _wiktionary,
        _ => _google,
    };

    /// <summary>Opens a connection to the dictionary ahead of the first lookup (Google shares the translator's).</summary>
    public static void WarmUp(DictionaryKind kind)
    {
        switch (kind)
        {
            case DictionaryKind.Reverso: Http.Warm(ReversoDictionary.Endpoint); break;
            case DictionaryKind.Wiktionary: Http.Warm(WiktionaryDictionary.Endpoint); break;
            default: Http.Warm(GoogleTranslator.PrimaryHost); break;
        }
    }

    public static bool IsSingleWord(string text) => DictionaryText.IsSingleWord(text);

    /// <param name="translation">The word's translation, into <paramref name="target"/>.</param>
    /// <param name="mainLanguage">The language definitions are shown in, whichever way the word is translated.</param>
    public async Task<DictionaryResult> LookupAsync(string word, string? source, string target, string translation,
        string mainLanguage, DictionaryKind kind, CancellationToken ct)
    {
        word = word.Trim();
        var key = new Key(kind, word.ToLowerInvariant(), source is null ? null : Languages.Base(source),
            Languages.Base(target), Languages.Base(mainLanguage));
        var index = _cache.FindIndex(e => e.Key == key);
        if (index >= 0)
        {
            var hit = _cache[index];
            _cache.RemoveAt(index);
            _cache.Insert(0, hit);
            return hit.Result;
        }

        var dictionary = Get(kind);
        var watch = Stopwatch.StartNew();
        var result = await dictionary.LookupAsync(word, source, target, ct);
        if (kind == DictionaryKind.Google && result.Source is { } wordLanguage && !Languages.Same(wordLanguage, mainLanguage))
            result = await DefineInAsync(result, translation.Trim(), mainLanguage, ct);
        Log.Info($"{dictionary.Name} dictionary: {result.Source ?? "?"} -> {target}, {result.Groups.Sum(g => g.Terms.Count)} terms in {watch.ElapsedMilliseconds} ms");

        _cache.Insert(0, (key, result));
        if (_cache.Count > CacheCapacity) _cache.RemoveRange(CacheCapacity, _cache.Count - CacheCapacity);
        return result;
    }

    /// <summary>
    /// Definitions in <paramref name="mainLanguage"/> for a word in another language: those of its
    /// translation («soup» → the Russian definitions of «суп»), or, when the dictionary has none,
    /// the word's own definitions translated. The examples of the replaced definitions stay as
    /// examples of the word.
    /// </summary>
    private async Task<DictionaryResult> DefineInAsync(DictionaryResult result, string translation, string mainLanguage, CancellationToken ct)
    {
        IReadOnlyList<DefinitionGroup> definitions = [];
        if (DictionaryText.IsSingleWord(translation))
        {
            try
            {
                var other = result.Source ?? result.Target;
                definitions = (await _google.LookupAsync(translation, mainLanguage, other, ct)).Definitions;
            }
            catch (TranslationException e)
            {
                Log.Error("Definitions of the translation failed", e);
            }
        }
        if (definitions.Count == 0 && result.Definitions.Count > 0)
            definitions = await TranslateDefinitionsAsync(result.Definitions, result.Source, mainLanguage, ct);

        var examples = result.Definitions
            .SelectMany(g => g.Definitions)
            .Where(d => d.Example is not null)
            .Select(d => new UsageExample(d.Example!, null))
            .Concat(result.Examples)
            .DistinctBy(e => e.Text, StringComparer.CurrentCultureIgnoreCase)
            .Take(GoogleDictionary.MaxExamples)
            .ToList();
        return result with { Definitions = definitions, Examples = examples };
    }

    /// <summary>
    /// The definitions translated in one request, a line each. If the lines do not come back one
    /// for one, nothing is shown rather than definitions matched to the wrong lines.
    /// </summary>
    private async Task<IReadOnlyList<DefinitionGroup>> TranslateDefinitionsAsync(IReadOnlyList<DefinitionGroup> groups,
        string? source, string mainLanguage, CancellationToken ct)
    {
        var lines = groups.SelectMany(g => g.Definitions).Select(d => d.Text.ReplaceLineEndings(" ")).ToList();
        try
        {
            var translated = (await _translator.TranslateAsync(string.Join("\n", lines), source, mainLanguage, ct)).Text
                .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (translated.Length != lines.Count) return [];

            var next = 0;
            return groups
                .Select(g => new DefinitionGroup(g.PartOfSpeech, g.Definitions.Select(_ => new DictionaryDefinition(translated[next++], null)).ToList()))
                .ToList();
        }
        catch (TranslationException e)
        {
            Log.Error("Translating definitions failed", e);
            return [];
        }
    }
}
