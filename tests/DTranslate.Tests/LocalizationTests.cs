using System.Text.RegularExpressions;
using DTranslate.Localization;

namespace DTranslate.Tests;

public class LocalizationTests
{
    public static TheoryData<string> Languages()
    {
        var data = new TheoryData<string>();
        foreach (var (code, _) in Loc.Supported) data.Add(code);
        return data;
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void Every_language_is_built_in_with_every_string(string language)
    {
        var english = Loc.Load(Loc.Fallback);
        var strings = Loc.Load(language);
        Assert.NotEmpty(strings);
        Assert.Empty(english.Keys.Except(strings.Keys));
        Assert.Empty(strings.Keys.Except(english.Keys));
        Assert.All(strings, s => Assert.False(string.IsNullOrWhiteSpace(s.Value), s.Key));
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void Translations_keep_the_placeholders(string language)
    {
        var english = Loc.Load(Loc.Fallback);
        foreach (var (key, text) in Loc.Load(language))
            Assert.True(Placeholders(english[key]).SetEquals(Placeholders(text)), $"{language}: {key}");
    }

    private static HashSet<string> Placeholders(string text) =>
        Regex.Matches(text, @"\{\d+\}").Select(m => m.Value).ToHashSet();

    [Fact]
    public void There_are_fifteen_languages() => Assert.Equal(15, Loc.Supported.Count);

    [Theory]
    [InlineData("ru", "ru")]
    [InlineData("DE", "de")]
    [InlineData("ms", "id")]  // Malay reads Indonesian
    [InlineData("uk", "en")]  // not translated: English
    [InlineData("", "en")]
    public void System_languages_without_a_translation_fall_back_to_english(string system, string expected) =>
        Assert.Equal(expected, Loc.Normalize(system));

    [Fact]
    public void A_chosen_language_wins_over_the_system() => Assert.Equal("ja", Loc.Resolve("ja"));

    [Fact]
    public void An_empty_or_unknown_setting_means_the_system_language()
    {
        Assert.Equal(Loc.SystemLanguage(), Loc.Resolve(""));
        Assert.Equal(Loc.SystemLanguage(), Loc.Resolve("xx"));
    }

    [Fact]
    public void A_missing_string_shows_its_key() => Assert.Equal("no.such.key", Loc.T("no.such.key"));
}
