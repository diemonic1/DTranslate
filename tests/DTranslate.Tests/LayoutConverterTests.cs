using DTranslate.Layout;
using static DTranslate.Layout.LayoutConverter;

namespace DTranslate.Tests;

/// <summary>Ported from the Kotlin KeyboardLayoutTextTest.</summary>
public class LayoutConverterTests
{
    private static string C(string text) => Convert(text).Text;

    [Fact]
    public void LatinKeystrokesBecomeCyrillic()
    {
        Assert.Equal("привет", C("ghbdtn"));
        Assert.Equal(Direction.ToRussian, Convert("ghbdtn").Direction);
    }

    [Fact]
    public void CyrillicKeystrokesBecomeLatin()
    {
        Assert.Equal("Hello", C("Руддщ"));
        Assert.Equal(Direction.ToEnglish, Convert("Руддщ").Direction);
    }

    [Fact]
    public void CapitalsKeepTheirCase()
    {
        Assert.Equal("Привет", C("Ghbdtn"));
        Assert.Equal("ПРИВЕТ", C("GHBDTN"));
    }

    [Theory]
    [InlineData("ghbdtn")]
    [InlineData("Руддщ")]
    [InlineData("rfr ltkf? ''")]
    [InlineData("ok, sure.")]
    public void ConvertingTwiceReturnsTheOriginal(string sample) => Assert.Equal(sample, C(C(sample)));

    [Fact]
    public void DigitsSpacesAndUnmappedCharactersAreLeftAlone()
    {
        Assert.Equal("привет 42 ыыы", C("ghbdtn 42 sss"));
        Assert.Equal("№ § €", C("№ § €"));
    }

    [Fact]
    public void LettersDecideTheDirectionNotPunctuation() => Assert.Equal("привет.", C("ghbdtn/"));

    [Fact]
    public void AnEvenSplitGoesToRussian() => Assert.Equal("приветпривет", C("приветghbdtn"));

    [Fact]
    public void EmptyStringIsNotSpecial() => Assert.Equal("", C(""));

    [Fact]
    public void EveryLetterSurvivesARoundTrip()
    {
        foreach (var c in "abcdefghijklmnopqrstuvwxyzабвгдеёжзийклмнопрстуфхцчшщъыьэюя")
        {
            var there = C(c.ToString());
            Assert.Equal(c.ToString(), C(there));
        }
    }
}
