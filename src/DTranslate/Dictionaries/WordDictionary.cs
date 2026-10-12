using System.Text.RegularExpressions;

namespace DTranslate.Dictionaries;

/// <summary>One more way to translate the word, with what that translation means back in the original language.</summary>
public sealed record DictionaryTerm(string Word, IReadOnlyList<string> Reverse);

/// <summary>Translations sharing a part of speech («Существительное»; empty when the service does not say).</summary>
public sealed record DictionaryGroup(string PartOfSpeech, IReadOnlyList<DictionaryTerm> Terms);

public sealed record DictionaryDefinition(string Text, string? Example);

public sealed record DefinitionGroup(string PartOfSpeech, IReadOnlyList<DictionaryDefinition> Definitions);

/// <summary>The word used in a sentence, with the sentence's translation when the service gives one.</summary>
public sealed record UsageExample(string Text, string? Translation);

public sealed record DictionaryResult(
    string Word,
    string? Source,
    string Target,
    IReadOnlyList<DictionaryGroup> Groups,
    IReadOnlyList<DefinitionGroup> Definitions,
    IReadOnlyList<UsageExample> Examples)
{
    public bool IsEmpty => Groups.Count == 0 && Definitions.Count == 0 && Examples.Count == 0;

    public static DictionaryResult Empty(string word, string? source, string target) => new(word, source, target, [], [], []);
}

/// <summary>A bilingual dictionary: more translations of a single word than a translator gives.</summary>
public interface IWordDictionary
{
    string Name { get; }

    /// <param name="source">Language of <paramref name="word"/>, or null if unknown.</param>
    /// <returns>An empty result when the service knows nothing or does not support the languages.</returns>
    /// <exception cref="Translation.TranslationException">The service failed or answered with an error.</exception>
    Task<DictionaryResult> LookupAsync(string word, string? source, string target, CancellationToken ct);
}

internal static partial class DictionaryText
{
    /// <summary>
    /// A selection worth a dictionary lookup: one word (hyphens and apostrophes allowed), not a
    /// phrase, a number or a long identifier.
    /// </summary>
    public static bool IsSingleWord(string text)
    {
        var word = text.Trim();
        return word.Length is >= 2 and <= 40 && !word.Any(char.IsWhiteSpace) && word.Any(char.IsLetter);
    }

    /// <summary>
    /// A part of speech given in English («noun») or abbreviated («n», «adj», «vt») as a key
    /// («noun», «adjective»…), named in the interface language only when shown
    /// (<see cref="PartOfSpeechName"/>), so cached results follow a language change. Anything
    /// else is kept as the service wrote it.
    /// </summary>
    public static string PartOfSpeech(string? pos)
    {
        var key = (pos ?? "").Trim().TrimEnd('.').ToLowerInvariant();
        return key switch
        {
            "" => "",
            "noun" or "n" or "nm" or "nf" or "nn" or "nmf" or "nfm" or "npl" or "nmpl" or "nfpl" => "noun",
            "verb" or "v" or "vt" or "vi" or "vr" or "vp" => "verb",
            "auxiliary verb" => "auxiliaryVerb",
            "adjective" or "adj" => "adjective",
            "adverb" or "adv" => "adverb",
            "pronoun" or "pron" => "pronoun",
            "preposition" or "prep" => "preposition",
            "conjunction" or "conj" => "conjunction",
            "interjection" or "interj" or "excl" => "interjection",
            "numeral" or "number" or "num" => "numeral",
            "article" or "art" => "article",
            "particle" or "part" => "particle",
            "abbreviation" or "abbr" => "abbreviation",
            "phrase" or "expr" => "phrase",
            "prefix" => "prefix",
            "suffix" => "suffix",
            _ => pos!.Trim(),
        };
    }

    private static readonly HashSet<string> PartOfSpeechKeys =
    [
        "noun", "verb", "auxiliaryVerb", "adjective", "adverb", "pronoun", "preposition", "conjunction",
        "interjection", "numeral", "article", "particle", "abbreviation", "phrase", "prefix", "suffix",
    ];

    /// <summary>A part of speech from <see cref="PartOfSpeech"/> in the interface language.</summary>
    public static string PartOfSpeechName(string pos) =>
        PartOfSpeechKeys.Contains(pos) ? Localization.Loc.T("pos." + pos) : pos;

    /// <summary>Text without the markup services put around the looked-up word (<c>&lt;b&gt;</c>, <c>&lt;em&gt;</c>).</summary>
    public static string StripTags(string text) => System.Net.WebUtility.HtmlDecode(Tags().Replace(text, "")).Trim();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tags();
}
