namespace DTranslate.Translation;

/// <summary>
/// Picks the target language: the main language, or the alternate one when the text is already
/// in the main language (Russian text goes to English, everything else to Russian).
/// </summary>
public static class DirectionResolver
{
    /// <summary>
    /// A local guess made before any request, so the common case needs only one round trip.
    /// </summary>
    public static string GuessTarget(string text, string main, string alternate) =>
        LooksLike(text, main) ? alternate : main;

    /// <summary>The target the detected source language actually calls for.</summary>
    public static string RequiredTarget(string detected, string main, string alternate) =>
        Languages.Same(detected, main) ? alternate : main;

    /// <summary>
    /// Whether most letters of <paramref name="text"/> are in the script of <paramref name="language"/>.
    /// For Russian, letters specific to Ukrainian and Belarusian count against it.
    /// </summary>
    public static bool LooksLike(string text, string language)
    {
        var script = ScriptOf(Languages.Base(language));
        int letters = 0, matching = 0;
        foreach (var c in text)
        {
            if (!char.IsLetter(c)) continue;
            letters++;
            if (script == Script.Cyrillic && Languages.Base(language) == "ru" && "іїєґўІЇЄҐЎ".Contains(c)) return false;
            if (ScriptOf(c) == script) matching++;
        }
        return letters > 0 && matching * 2 > letters;
    }

    /// <summary>
    /// Whether <paramref name="detected"/> may be a misreading of <paramref name="language"/>: a
    /// different language in the same non-Latin script, as when a single Russian word such as
    /// «холодильник» is taken for Ukrainian. Latin-script languages are told apart reliably enough.
    /// </summary>
    public static bool IsLookalike(string detected, string language)
    {
        var script = ScriptOf(Languages.Base(language));
        return script != Script.Latin && !Languages.Same(detected, language) && ScriptOf(Languages.Base(detected)) == script;
    }

    private enum Script { Latin, Cyrillic, Greek, Arabic, Hebrew, Han, Kana, Hangul, Thai, Devanagari, Other }

    private static Script ScriptOf(string code) => code switch
    {
        "ru" or "uk" or "be" or "bg" or "sr" or "mk" or "kk" or "ky" or "tg" or "mn" => Script.Cyrillic,
        "el" => Script.Greek,
        "ar" or "fa" or "ur" => Script.Arabic,
        "he" or "iw" => Script.Hebrew,
        "zh" => Script.Han,
        "ja" => Script.Kana,
        "ko" => Script.Hangul,
        "th" => Script.Thai,
        "hi" => Script.Devanagari,
        _ => Script.Latin,
    };

    private static Script ScriptOf(char c) => c switch
    {
        <= 'ɏ' => Script.Latin,
        >= 'Ͱ' and <= 'Ͽ' => Script.Greek,
        >= 'Ѐ' and <= 'ԯ' => Script.Cyrillic,
        >= '֐' and <= '׿' => Script.Hebrew,
        >= '؀' and <= 'ۿ' => Script.Arabic,
        >= 'ऀ' and <= 'ॿ' => Script.Devanagari,
        >= '฀' and <= '๿' => Script.Thai,
        >= '぀' and <= 'ヿ' => Script.Kana,
        >= '一' and <= '鿿' => Script.Han,
        >= '가' and <= '힯' => Script.Hangul,
        _ => Script.Other,
    };
}
