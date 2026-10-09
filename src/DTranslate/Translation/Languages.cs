namespace DTranslate.Translation;

/// <summary>Language codes the app offers, with Russian names.</summary>
public static class Languages
{
    public sealed record Language(string Code, string Name)
    {
        public override string ToString() => Name;
    }

    /// <summary>Languages both Google and DeepL translate into, alphabetically by Russian name.</summary>
    public static readonly IReadOnlyList<Language> Selectable = new Language[]
    {
        new("en", "Английский"), new("ar", "Арабский"), new("bg", "Болгарский"),
        new("hu", "Венгерский"), new("el", "Греческий"), new("da", "Датский"),
        new("id", "Индонезийский"), new("es", "Испанский"), new("it", "Итальянский"),
        new("zh", "Китайский"), new("ko", "Корейский"), new("lv", "Латышский"),
        new("lt", "Литовский"), new("de", "Немецкий"), new("nl", "Нидерландский"),
        new("nb", "Норвежский"), new("pl", "Польский"), new("pt", "Португальский"),
        new("ro", "Румынский"), new("ru", "Русский"), new("sk", "Словацкий"),
        new("sl", "Словенский"), new("tr", "Турецкий"), new("uk", "Украинский"),
        new("fi", "Финский"), new("fr", "Французский"), new("cs", "Чешский"),
        new("sv", "Шведский"), new("et", "Эстонский"), new("ja", "Японский"),
    };

    private static readonly Dictionary<string, string> Extra = new(StringComparer.OrdinalIgnoreCase)
    {
        ["be"] = "Белорусский", ["kk"] = "Казахский", ["uz"] = "Узбекский", ["az"] = "Азербайджанский",
        ["hy"] = "Армянский", ["ka"] = "Грузинский", ["he"] = "Иврит", ["iw"] = "Иврит",
        ["hi"] = "Хинди", ["th"] = "Тайский", ["vi"] = "Вьетнамский", ["fa"] = "Персидский",
        ["sr"] = "Сербский", ["hr"] = "Хорватский", ["mk"] = "Македонский", ["la"] = "Латинский",
        ["ga"] = "Ирландский", ["is"] = "Исландский", ["ms"] = "Малайский", ["tl"] = "Филиппинский",
        ["no"] = "Норвежский", ["ca"] = "Каталанский", ["eo"] = "Эсперанто", ["tg"] = "Таджикский",
        ["ky"] = "Киргизский", ["mn"] = "Монгольский", ["bn"] = "Бенгальский", ["ur"] = "Урду",
    };

    /// <summary>The base part of a code: <c>zh-CN</c> → <c>zh</c>, <c>EN-US</c> → <c>en</c>.</summary>
    public static string Base(string code)
    {
        var dash = code.IndexOf('-');
        return (dash > 0 ? code[..dash] : code).ToLowerInvariant();
    }

    public static bool Same(string? a, string? b) =>
        a is not null && b is not null && Base(a) == Base(b);

    public static string Name(string? code)
    {
        if (string.IsNullOrEmpty(code)) return "Неизвестный";
        var key = Base(code);
        foreach (var language in Selectable)
            if (language.Code == key) return language.Name;
        return Extra.TryGetValue(key, out var name) ? name : code.ToUpperInvariant();
    }
}
