using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;

namespace DTranslate.Views;

/// <summary>Fonts offered for the translation popup: the theme's own, then every installed one.</summary>
internal static class PopupFonts
{
    /// <param name="Value">What is stored in the settings: the family name, or empty for the theme's font.</param>
    /// <param name="Family">The font to show the name in.</param>
    /// <param name="FixedName">The font's own name; null for the default, named in the interface language.</param>
    public sealed record Choice(string Value, string? FixedName, FontFamily? Family)
    {
        public string Name => FixedName ?? Localization.Loc.T("font.default", ThemeFontName);
    }

    private static Choice[]? _all;

    /// <summary>Built on first use: listing the system fonts takes a moment.</summary>
    public static Choice[] All => _all ??= Load();

    public static Choice Find(string? value) =>
        All.FirstOrDefault(c => string.Equals(c.Value, value ?? "", StringComparison.OrdinalIgnoreCase)) ?? All[0];

    /// <summary>
    /// The font the theme gives text in controls (WPF's Fluent theme, i.e. the Windows 11 interface
    /// font), used when no font is chosen. Read from the theme rather than written here, so it
    /// stays right if the theme changes it.
    /// </summary>
    public static FontFamily ThemeFamily =>
        Application.Current?.TryFindResource("ContentControlThemeFontFamily") as FontFamily ?? SystemFonts.MessageFontFamily;

    /// <summary>The theme's font by name: «Segoe UI».</summary>
    public static string ThemeFontName => ThemeFamily.Source.Split(',')[0].Trim();

    /// <summary>
    /// Whether <paramref name="choice"/> fits what was typed in the search: part of its name or
    /// family, any case. The default is always kept, so the way back is never filtered out.
    /// </summary>
    public static bool Matches(Choice choice, string? query)
    {
        var text = (query ?? "").Trim();
        return text.Length == 0 || choice.Value.Length == 0 ||
               choice.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase) ||
               choice.Value.Contains(text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The font to use for <paramref name="value"/>, or null for the theme's font.</summary>
    public static FontFamily? Family(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : Find(value) is { Value.Length: > 0, Family: { } family } ? family : null;

    private static Choice[] Load()
    {
        var russian = XmlLanguage.GetLanguage("ru-RU");
        var fonts = Fonts.SystemFontFamilies
            .Select(family => new Choice(family.Source, DisplayName(family, russian), family))
            .GroupBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => g.First())
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase);
        return [new Choice("", null, ThemeFamily), .. fonts];
    }

    /// <summary>The Russian name if the font has one, otherwise the English one, otherwise its file name.</summary>
    private static string DisplayName(FontFamily family, XmlLanguage russian) =>
        family.FamilyNames.TryGetValue(russian, out var name) && !string.IsNullOrWhiteSpace(name) ? name
        : family.FamilyNames.TryGetValue(XmlLanguage.GetLanguage("en-us"), out var english) && !string.IsNullOrWhiteSpace(english) ? english
        : family.Source;
}
