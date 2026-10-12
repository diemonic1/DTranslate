using System.Windows.Media;
using DTranslate.Views;

namespace DTranslate.Tests;

public class ColorMathTests
{
    [Theory]
    [InlineData("#FF0000")]
    [InlineData("#00FF00")]
    [InlineData("#0000FF")]
    [InlineData("#FFB900")]
    [InlineData("#8764B8")]
    [InlineData("#7A7574")]
    [InlineData("#000000")]
    [InlineData("#FFFFFF")]
    public void Hsv_round_trip_keeps_the_colour(string hex)
    {
        var color = LoadingBarColors.ParseHex(hex)!.Value;
        var (h, s, v) = ColorMath.ToHsv(color);
        Assert.Equal(hex, LoadingBarColors.Format(ColorMath.FromHsv(h, s, v)));
    }

    [Fact]
    public void Pure_hues_sit_where_expected()
    {
        Assert.Equal(0, ColorMath.ToHsv(Colors.Red).Hue, 3);
        Assert.Equal(120, ColorMath.ToHsv(Color.FromRgb(0, 255, 0)).Hue, 3);
        Assert.Equal(240, ColorMath.ToHsv(Colors.Blue).Hue, 3);
        Assert.Equal(0, ColorMath.ToHsv(Colors.Gray).Saturation, 3);
    }
}

public class LoadingBarColorsTests
{
    [Theory]
    [InlineData("#12ab34", "#12AB34")]
    [InlineData("12AB34", "#12AB34")]
    [InlineData(" #f0a ", "#FF00AA")]
    public void Parses_typed_codes(string text, string expected) =>
        Assert.Equal(expected, LoadingBarColors.Format(LoadingBarColors.ParseHex(text)!.Value));

    [Theory]
    [InlineData("")]
    [InlineData("#12ab3")]
    [InlineData("#12ab3g")]
    [InlineData("red")]
    public void Rejects_what_is_not_a_code(string text) =>
        Assert.Null(LoadingBarColors.ParseHex(text));

    [Theory]
    [InlineData("", "color.accent")]
    [InlineData("#16c60c", "color.green")]
    public void Names_ready_colours(string value, string key) =>
        Assert.Equal(DTranslate.Localization.Loc.T(key), LoadingBarColors.Name(value));

    [Fact]
    public void Shows_the_code_of_the_users_own_colour() =>
        Assert.Equal("#12AB34", LoadingBarColors.Name("#12ab34"));
}
