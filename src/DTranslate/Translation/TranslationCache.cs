namespace DTranslate.Translation;

/// <summary>
/// The last <see cref="Capacity"/> translations, usable in both directions: after
/// «hello» → «привет», asking for «привет» returns «hello» without a request.
/// Kept in memory only.
/// </summary>
public sealed class TranslationCache
{
    public const int Capacity = 20;

    private sealed record Entry(string Source, string? SourceLanguage, string Translation, string TargetLanguage, string TranslatorName);

    // Most recently used first.
    private readonly List<Entry> _entries = new();

    public int Count => _entries.Count;

    public TranslationOutcome? Find(string text)
    {
        var key = Normalize(text);
        if (key.Length == 0) return null;

        for (var i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            TranslationOutcome? hit = null;
            if (Same(entry.Source, key))
                hit = new TranslationOutcome(entry.Translation, entry.SourceLanguage, entry.TargetLanguage, entry.TranslatorName, FromCache: true);
            else if (Same(entry.Translation, key))
                hit = new TranslationOutcome(entry.Source, entry.TargetLanguage, entry.SourceLanguage ?? "", entry.TranslatorName, FromCache: true);

            if (hit is null) continue;
            _entries.RemoveAt(i);
            _entries.Insert(0, entry);
            return hit;
        }
        return null;
    }

    public void Add(string text, TranslationOutcome outcome)
    {
        var source = Normalize(text);
        var translation = Normalize(outcome.Text);
        if (source.Length == 0 || translation.Length == 0) return;

        // A newer translation of either side replaces the old pair.
        _entries.RemoveAll(e => Same(e.Source, source) || Same(e.Translation, source) ||
                                Same(e.Source, translation) || Same(e.Translation, translation));
        _entries.Insert(0, new Entry(source, outcome.Source, translation, outcome.Target, outcome.TranslatorName));
        if (_entries.Count > Capacity) _entries.RemoveRange(Capacity, _entries.Count - Capacity);
    }

    private static string Normalize(string text) => text.Trim();

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.CurrentCultureIgnoreCase);
}
