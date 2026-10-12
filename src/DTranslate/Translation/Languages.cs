using System.Globalization;

namespace DTranslate.Translation;

/// <summary>Language codes the app offers, named in the interface language.</summary>
public static class Languages
{
    public sealed record Language(string Code, string Name)
    {
        public override string ToString() => Name;
    }

    /// <summary>Languages both Google and DeepL translate into.</summary>
    private static readonly string[] SelectableCodes =
    [
        "en", "ar", "bg", "hu", "el", "da", "id", "es", "it", "zh", "ko", "lv", "lt", "de", "nl",
        "nb", "pl", "pt", "ro", "ru", "sk", "sl", "tr", "uk", "fi", "fr", "cs", "sv", "et", "ja",
    ];

    private static (string Culture, IReadOnlyList<Language> List)? _selectable;

    /// <summary>
    /// <see cref="SelectableCodes"/> named and sorted in the interface language; built again when
    /// the interface language changes.
    /// </summary>
    public static IReadOnlyList<Language> Selectable
    {
        get
        {
            var culture = CultureInfo.CurrentUICulture;
            if (_selectable is { } cached && cached.Culture == culture.Name) return cached.List;
            var comparer = StringComparer.Create(culture, ignoreCase: true);
            var list = SelectableCodes.Select(c => new Language(c, Name(c))).OrderBy(l => l.Name, comparer).ToList();
            _selectable = (culture.Name, list);
            return list;
        }
    }

    /// <summary>The base part of a code: <c>zh-CN</c> → <c>zh</c>, <c>EN-US</c> → <c>en</c>.</summary>
    public static string Base(string code)
    {
        var dash = code.IndexOf('-');
        return (dash > 0 ? code[..dash] : code).ToLowerInvariant();
    }

    public static bool Same(string? a, string? b) =>
        a is not null && b is not null && Base(a) == Base(b);

    /// <summary>
    /// The language's name in the interface language («Английский», «Englisch»), from the
    /// system's language data; the code itself when that does not know it.
    /// </summary>
    public static string Name(string? code)
    {
        if (string.IsNullOrEmpty(code)) return Localization.Loc.T("lang.unknown");
        var key = Base(code) switch
        {
            "iw" => "he",
            "nb" => "no", // «Norwegian», not «Norwegian Bokmål»
            var other => other,
        };
        try
        {
            var culture = CultureInfo.GetCultureInfo(key);
            // Codes the system does not know come back as made-up cultures named "Unknown…".
            if (culture.EnglishName.StartsWith("Unknown", StringComparison.Ordinal) || culture.DisplayName == key)
                return code.ToUpperInvariant();
            return Capitalize(culture.DisplayName, CultureInfo.CurrentUICulture);
        }
        catch (CultureNotFoundException)
        {
            return code.ToUpperInvariant();
        }
    }

    /// <summary>Some languages write language names in lower case («английский»); a list item starts with a capital.</summary>
    private static string Capitalize(string name, CultureInfo culture) =>
        name.Length == 0 ? name : char.ToUpper(name[0], culture) + name[1..];
}
