using DTranslate.Views;

namespace DTranslate.Tests;

public class PopupFontsTests
{
    [Fact]
    public void Offers_the_themes_font_first_then_installed_fonts()
    {
        Assert.Equal("", PopupFonts.All[0].Value);
        Assert.Contains(PopupFonts.All, c => c.Value == "Arial");
    }

    [Fact]
    public void Empty_means_the_themes_font() => Assert.Null(PopupFonts.Family(""));

    [Fact]
    public void Finds_a_saved_font_ignoring_case() => Assert.Equal("Arial", PopupFonts.Find("arial").Value);

    [Fact]
    public void A_font_no_longer_installed_falls_back_to_the_default() =>
        Assert.Equal("", PopupFonts.Find("No Such Font 123").Value);
}

public class PopupFontsSearchTests
{
    [Fact]
    public void The_default_names_the_theme_font() =>
        Assert.Contains($"({PopupFonts.ThemeFontName})", PopupFonts.All[0].Name);

    [Theory]
    [InlineData("", true)]
    [InlineData("  ", true)]
    [InlineData("arial", true)]
    [InlineData("RIA", true)]
    [InlineData("times", false)]
    public void Search_finds_part_of_the_name_in_any_case(string query, bool expected) =>
        Assert.Equal(expected, PopupFonts.Matches(new PopupFonts.Choice("Arial", "Arial", null), query));

    [Fact]
    public void The_default_is_never_filtered_out() =>
        Assert.True(PopupFonts.Matches(PopupFonts.All[0], "no such font"));
}
