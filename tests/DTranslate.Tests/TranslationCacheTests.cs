using DTranslate.Translation;

namespace DTranslate.Tests;

public class TranslationCacheTests
{
    private static TranslationOutcome Outcome(string text, string source, string target) => new(text, source, target, "Google");

    [Fact]
    public void ReturnsTheTranslationForTheSameText()
    {
        var cache = new TranslationCache();
        cache.Add("hello", Outcome("привет", "en", "ru"));

        var hit = cache.Find("hello");
        Assert.NotNull(hit);
        Assert.Equal("привет", hit.Text);
        Assert.Equal("en", hit.Source);
        Assert.Equal("ru", hit.Target);
        Assert.True(hit.FromCache);
    }

    [Fact]
    public void WorksInTheOtherDirection()
    {
        var cache = new TranslationCache();
        cache.Add("hello", Outcome("привет", "en", "ru"));

        var hit = cache.Find("привет");
        Assert.NotNull(hit);
        Assert.Equal("hello", hit.Text);
        Assert.Equal("ru", hit.Source);
        Assert.Equal("en", hit.Target);
    }

    [Fact]
    public void WorksForOtherLanguages()
    {
        var cache = new TranslationCache();
        cache.Add("Guten Morgen", Outcome("Доброе утро", "de", "ru"));
        Assert.Equal("Guten Morgen", cache.Find("Доброе утро")?.Text);
        Assert.Equal("de", cache.Find("Доброе утро")?.Target);
    }

    [Fact]
    public void IgnoresSurroundingWhitespaceAndCase()
    {
        var cache = new TranslationCache();
        cache.Add("  Hello\r\n", Outcome("Привет", "en", "ru"));
        Assert.Equal("Привет", cache.Find("hello")?.Text);
        Assert.Equal("Hello", cache.Find(" привет ")?.Text);
    }

    [Fact]
    public void UnknownTextIsAMiss() => Assert.Null(new TranslationCache().Find("hello"));

    [Fact]
    public void KeepsOnlyTheLastTwenty()
    {
        var cache = new TranslationCache();
        for (var i = 0; i < 25; i++) cache.Add($"word{i}", Outcome($"слово{i}", "en", "ru"));

        Assert.Equal(TranslationCache.Capacity, cache.Count);
        Assert.Null(cache.Find("word0"));
        Assert.Null(cache.Find("word4"));
        Assert.NotNull(cache.Find("word5"));
        Assert.NotNull(cache.Find("слово24"));
    }

    [Fact]
    public void UsingAnEntryKeepsItFromBeingEvicted()
    {
        var cache = new TranslationCache();
        for (var i = 0; i < 20; i++) cache.Add($"word{i}", Outcome($"слово{i}", "en", "ru"));
        Assert.NotNull(cache.Find("слово0")); // word0 becomes the most recent
        cache.Add("new", Outcome("новое", "en", "ru"));

        Assert.NotNull(cache.Find("word0"));
        Assert.Null(cache.Find("word1"));
    }

    [Fact]
    public void ANewerTranslationReplacesTheOldPair()
    {
        var cache = new TranslationCache();
        cache.Add("hello", Outcome("привет", "en", "ru"));
        cache.Add("hello", new TranslationOutcome("здравствуйте", "en", "ru", "DeepL"));

        Assert.Equal(1, cache.Count);
        Assert.Equal("здравствуйте", cache.Find("hello")?.Text);
        Assert.Null(cache.Find("привет"));
    }
}
