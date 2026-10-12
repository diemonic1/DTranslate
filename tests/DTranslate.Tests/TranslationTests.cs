using DTranslate.Translation;

namespace DTranslate.Tests;

public class DirectionResolverTests
{
    [Theory]
    [InlineData("Hello world", "ru")]
    [InlineData("Привет, мир", "en")]
    [InlineData("Bonjour le monde", "ru")]
    [InlineData("Привіт, як справи? Ці слова їм", "ru")] // Ukrainian letters: not Russian
    [InlineData("API ключ для сервиса", "en")]          // mostly Cyrillic
    [InlineData("12345 !!!", "ru")]                     // no letters: translate into the main language
    public void GuessesTheTarget(string text, string expected) =>
        Assert.Equal(expected, DirectionResolver.GuessTarget(text, "ru", "en"));

    [Theory]
    [InlineData("ru", "en")]
    [InlineData("RU", "en")]
    [InlineData("en", "ru")]
    [InlineData("uk", "ru")]
    [InlineData("zh-CN", "ru")]
    public void DetectedLanguageDecidesTheRequiredTarget(string detected, string expected) =>
        Assert.Equal(expected, DirectionResolver.RequiredTarget(detected, "ru", "en"));
}

public class GoogleParsingTests
{
    [Fact]
    public void PrimaryResponseJoinsSentences()
    {
        const string json = """
            {"sentences":[{"trans":"Привет, мир. ","orig":"Hello world. ","backend":10},
                          {"trans":"Как вы?","orig":"How are you?","backend":10},
                          {"translit":"Privet"}],
             "src":"en","confidence":0.98}
            """;
        var result = GoogleTranslator.ParsePrimary(json);
        Assert.Equal("Привет, мир. Как вы?", result.Text);
        Assert.Equal("en", result.DetectedLanguage);
    }

    [Fact]
    public void EmptyPrimaryResponseIsAnError() =>
        Assert.Throws<TranslationException>(() => GoogleTranslator.ParsePrimary("""{"sentences":[],"src":"en"}"""));

    [Fact]
    public void BrokenJsonIsAnError() =>
        Assert.Throws<TranslationException>(() => GoogleTranslator.ParsePrimary("<html>Sorry</html>"));

    [Theory]
    [InlineData("""[["Hello world","ru"]]""")]
    [InlineData("""["Hello world","ru"]""")]
    public void FallbackResponseHasTwoShapes(string json)
    {
        var result = GoogleTranslator.ParseFallback(json);
        Assert.Equal("Hello world", result.Text);
        Assert.Equal("ru", result.DetectedLanguage);
    }
}

public class DeepLTests
{
    [Fact]
    public void ParsesTranslationAndDetectedLanguage()
    {
        var result = DeepLTranslator.Parse(
            """{"translations":[{"detected_source_language":"EN","text":"Привет, мир.","is_language_detection_confident":false}]}""");
        Assert.Equal("Привет, мир.", result.Text);
        Assert.Equal("en", result.DetectedLanguage);
    }

    [Fact]
    public void EmptyResponseIsAnError() =>
        Assert.Throws<TranslationException>(() => DeepLTranslator.Parse("""{"translations":[]}"""));

    [Fact]
    public void LongTextIsSplitOnWhitespaceWithoutLosingAnything()
    {
        var text = string.Join(" ", Enumerable.Repeat("слово", 3000));
        var parts = DeepLTranslator.Split(text).ToList();
        Assert.True(parts.Count > 1);
        Assert.All(parts, p => Assert.True(p.Length <= 5000));
        Assert.Equal(text, string.Concat(parts));
        Assert.All(parts.SkipLast(1), p => Assert.EndsWith(" ", p));
    }
}

public class WhitespaceTests
{
    [Theory]
    [InlineData("hello ", "привет", "привет ")]
    [InlineData("\nhello\r\n", " привет ", "\nпривет\r\n")]
    [InlineData("hello", "привет", "привет")]
    public void KeepsTheSelectionsSurroundingWhitespace(string original, string translation, string expected) =>
        Assert.Equal(expected, TranslationService.KeepSurroundingWhitespace(original, translation));
}

public class LanguagesTests
{
    [Theory]
    [InlineData("ru", "en", "Английский")]
    [InlineData("ru", "zh-CN", "Китайский")]
    [InlineData("ru", "EN-US", "Английский")]
    [InlineData("de", "en", "Englisch")]
    [InlineData("en", "nb", "Norwegian")]
    [InlineData("en", "iw", "Hebrew")]
    [InlineData("ru", "xx", "XX")]
    public void Names_languages_in_the_interface_language(string ui, string code, string expected)
    {
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(ui);
        try
        {
            Assert.Equal(expected, Languages.Name(code));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void An_unknown_code_is_named_as_unknown() =>
        Assert.False(string.IsNullOrEmpty(Languages.Name(null)));
}

public class ServiceProbeTests
{
    [Theory]
    [InlineData("Hi", true)]
    [InlineData("hello", true)]
    [InlineData("Hello!", true)]
    [InlineData(" Hey there. ", true)]
    [InlineData("Greetings", true)]
    [InlineData("privet", false)]
    [InlineData("привет", false)]
    [InlineData("Goodbye", false)]
    public void Recognizes_correct_translations_of_privet(string translation, bool expected) =>
        Assert.Equal(expected, ServiceProbe.IsExpected(translation));
}
