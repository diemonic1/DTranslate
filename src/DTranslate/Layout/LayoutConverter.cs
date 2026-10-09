namespace DTranslate.Layout;

/// <summary>
/// Retypes text typed on the wrong keyboard layout: <c>ghbdtn</c> → <c>привет</c>, <c>Руддщ</c> → <c>Hello</c>.
/// Ported from the Kotlin <c>KeyboardLayoutText</c>.
/// </summary>
/// <remarks>
/// The direction is chosen by the characters only one layout produces. Characters both layouts
/// have — <c>.</c> and <c>,</c> sit on different keys in each — get no vote, so punctuation never
/// decides the direction. The active system layout is deliberately ignored: people often fix the
/// layout by hand before pressing the shortcut.
/// </remarks>
public static class LayoutConverter
{
    public enum Direction
    {
        /// <summary>Latin keystrokes meant as Russian.</summary>
        ToRussian,

        /// <summary>Russian keystrokes meant as English.</summary>
        ToEnglish,
    }

    public sealed record Conversion(string Text, Direction Direction);

    private static readonly (Dictionary<char, char> EnToRu, Dictionary<char, char> RuToEn) Table = Build(
        ("qwertyuiop[]", "йцукенгшщзхъ"),
        ("asdfghjkl;'", "фывапролджэ"),
        ("zxcvbnm,./", "ячсмитьбю."),
        ("QWERTYUIOP{}", "ЙЦУКЕНГШЩЗХЪ"),
        ("ASDFGHJKL:\"", "ФЫВАПРОЛДЖЭ"),
        ("ZXCVBNM<>?", "ЯЧСМИТЬБЮ,"),
        ("`~", "ёЁ"));

    public static Conversion Convert(string text)
    {
        var toRussian = Score(text, Table.EnToRu, Table.RuToEn);
        var toEnglish = Score(text, Table.RuToEn, Table.EnToRu);
        // An even split goes to Russian, matching the original's forward-first tie-break.
        return toEnglish > toRussian
            ? new Conversion(Apply(text, Table.RuToEn), Direction.ToEnglish)
            : new Conversion(Apply(text, Table.EnToRu), Direction.ToRussian);
    }

    private static int Score(string text, Dictionary<char, char> candidate, Dictionary<char, char> rival)
    {
        var score = 0;
        foreach (var c in text)
            if (candidate.ContainsKey(c) && !rival.ContainsKey(c)) score++;
        return score;
    }

    private static string Apply(string text, Dictionary<char, char> map) =>
        string.Create(text.Length, text, (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
                span[i] = map.TryGetValue(source[i], out var mapped) ? mapped : source[i];
        });

    private static (Dictionary<char, char>, Dictionary<char, char>) Build(params (string En, string Ru)[] rows)
    {
        var forward = new Dictionary<char, char>();
        var backward = new Dictionary<char, char>();
        foreach (var (en, ru) in rows)
        {
            if (en.Length != ru.Length) throw new InvalidOperationException($"Layout rows differ in length: {en} / {ru}");
            for (var i = 0; i < en.Length; i++)
            {
                forward[en[i]] = ru[i];
                backward[ru[i]] = en[i];
            }
        }
        return (forward, backward);
    }
}
