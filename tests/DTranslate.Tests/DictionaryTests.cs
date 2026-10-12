using DTranslate.Dictionaries;
using DTranslate.Translation;

namespace DTranslate.Tests;

public class DictionaryTextTests
{
    [Theory]
    [InlineData("холодильник", true)]
    [InlineData("  soup\r\n", true)]
    [InlineData("well-known", true)]
    [InlineData("don't", true)]
    [InlineData("a", false)]           // too short
    [InlineData("thick soup", false)]  // a phrase
    [InlineData("12345", false)]       // no letters
    [InlineData("", false)]
    public void Recognizes_single_words(string text, bool expected) =>
        Assert.Equal(expected, DictionaryText.IsSingleWord(text));

    [Theory]
    [InlineData("noun", "noun")]
    [InlineData("nm", "noun")]
    [InlineData("vt", "verb")]
    [InlineData("adj.", "adjective")]
    [InlineData("auxiliary verb", "auxiliaryVerb")]
    [InlineData("", "")]
    [InlineData("unknown", "unknown")]
    public void Turns_parts_of_speech_into_keys(string pos, string expected) =>
        Assert.Equal(expected, DictionaryText.PartOfSpeech(pos));

    [Fact]
    public void Strips_markup_around_the_word() =>
        Assert.Equal("a bowl of tomato soup & bread", DictionaryText.StripTags("a bowl of tomato <b>soup</b> &amp; bread"));
}

public class GoogleDictionaryTests
{
    // Shortened from a real answer for "soup", en → ru.
    private const string Soup = """
        {"sentences":[{"trans":"суп","orig":"soup","backend":2}],
         "dict":[
          {"pos":"noun","terms":["суп","похлебка"],"entry":[
            {"word":"суп","reverse_translation":["soup","broth","bisque"],"score":0.56},
            {"word":"похлебка","reverse_translation":["soup","pottage"],"score":0.003}],"base_form":"soup","pos_enum":1},
          {"pos":"verb","terms":["повышать мощность"],"entry":[
            {"word":"повышать мощность","reverse_translation":["soup"],"score":3.5E-5}],"base_form":"soup","pos_enum":2}],
         "src":"en","confidence":1.0,
         "definitions":[
          {"pos":"noun","entry":[
            {"gloss":"a liquid dish, typically made by boiling meat, fish, or vegetables, etc., in stock or water.","definition_id":"a","example":"a bowl of tomato soup"},
            {"gloss":"a substance or mixture perceived to resemble soup in appearance or consistency.","definition_id":"b","example":"the waves and the water beyond have become a thick brown soup"}],"base_form":"soup","pos_enum":1}],
         "examples":{"example":[
          {"text":"a bowl of tomato <b>soup</b>","definition_id":"a"},
          {"text":"we had to <b>soup</b> up the show for the new venue","definition_id":"c"}]}}
        """;

    [Fact]
    public void Groups_translations_by_part_of_speech_with_reverse_translations()
    {
        var result = GoogleDictionary.Parse(Soup, "soup", "en", "ru");

        Assert.Equal(["noun", "verb"], result.Groups.Select(g => g.PartOfSpeech));
        var first = result.Groups[0].Terms[0];
        Assert.Equal("суп", first.Word);
        Assert.Equal(["soup", "broth", "bisque"], first.Reverse);
        Assert.Equal("похлебка", result.Groups[0].Terms[1].Word);
        Assert.Equal("en", result.Source);
    }

    [Fact]
    public void Reads_definitions_with_their_examples()
    {
        var result = GoogleDictionary.Parse(Soup, "soup", "en", "ru");

        var nouns = Assert.Single(result.Definitions);
        Assert.Equal("noun", nouns.PartOfSpeech);
        Assert.Equal(2, nouns.Definitions.Count);
        Assert.StartsWith("a liquid dish", nouns.Definitions[0].Text);
        Assert.Equal("a bowl of tomato soup", nouns.Definitions[0].Example);
    }

    [Fact]
    public void Keeps_only_examples_not_shown_with_a_definition()
    {
        var result = GoogleDictionary.Parse(Soup, "soup", "en", "ru");

        var example = Assert.Single(result.Examples);
        Assert.Equal("we had to soup up the show for the new venue", example.Text);
    }

    [Fact]
    public void A_phrase_gives_an_empty_result()
    {
        var result = GoogleDictionary.Parse("""{"sentences":[{"trans":"густой суп"}],"src":"en"}""", "thick soup", "en", "ru");
        Assert.True(result.IsEmpty);
    }

    [Fact]
    public void Broken_json_is_a_translation_error() =>
        Assert.Throws<TranslationException>(() => GoogleDictionary.Parse("<html>", "soup", "en", "ru"));
}

public class ReversoDictionaryTests
{
    // Shortened from a real answer for "холодильник", ru → en.
    private const string Fridge = """
        {"error":false,"success":true,"sources":[{"source":"холодильник","displaySource":"холодильник","translations":[
          {"translation":"refrigerator","pos":"n","contexts":[
            {"source":"Старый <em>холодильник</em> постоянно издавал запах.","target":"The old <em>refrigerator</em> emitted a constant stink.","isGood":true}]},
          {"translation":"fridge","pos":"n","contexts":[]},
          {"translation":"refrigerated","pos":"","contexts":[]},
          {"translation":"...","pos":"","contexts":[]}]}]}
        """;

    [Fact]
    public void Groups_translations_by_part_of_speech()
    {
        var result = ReversoDictionary.Parse(Fridge, "холодильник", "ru", "en");

        Assert.Equal(2, result.Groups.Count);
        Assert.Equal("noun", result.Groups[0].PartOfSpeech);
        Assert.Equal(["refrigerator", "fridge"], result.Groups[0].Terms.Select(t => t.Word));
        Assert.Equal("", result.Groups[1].PartOfSpeech);
        Assert.Equal("refrigerated", Assert.Single(result.Groups[1].Terms).Word);
        Assert.Empty(result.Definitions);
    }

    [Fact]
    public void Takes_examples_from_contexts_without_markup()
    {
        var result = ReversoDictionary.Parse(Fridge, "холодильник", "ru", "en");

        var example = Assert.Single(result.Examples);
        Assert.Equal("Старый холодильник постоянно издавал запах.", example.Text);
        Assert.Equal("The old refrigerator emitted a constant stink.", example.Translation);
    }

    [Fact]
    public void An_error_answer_is_a_translation_error()
    {
        var e = Assert.Throws<TranslationException>(() => ReversoDictionary.Parse(
            """{"error":true,"success":false,"message":"Unsupported Direction: en-uk","source":"house"}""", "house", "en", "uk"));
        Assert.Contains("Unsupported Direction", e.Message);
    }

    [Theory]
    [InlineData("ru", true)]
    [InlineData("en-US", true)]
    [InlineData("uk", false)]
    [InlineData("ko", false)]
    public void Knows_its_languages(string language, bool expected) =>
        Assert.Equal(expected, ReversoDictionary.IsSupported(language));

    [Fact]
    public async Task Unsupported_languages_give_an_empty_result_without_a_request()
    {
        var result = await new ReversoDictionary().LookupAsync("будинок", "uk", "en", CancellationToken.None);
        Assert.True(result.IsEmpty);
    }
}

public class DictionaryProbeTests
{
    private sealed class FakeDictionary(Func<CancellationToken, Task> answer) : IWordDictionary
    {
        public string Name => "Fake";

        public async Task<DictionaryResult> LookupAsync(string word, string? source, string target, CancellationToken ct)
        {
            await answer(ct);
            return DictionaryResult.Empty(word, source, target);
        }
    }

    [Fact]
    public async Task Any_answer_that_is_not_an_error_counts()
    {
        var result = await ServiceProbe.ProbeAsync(new FakeDictionary(_ => Task.CompletedTask));
        Assert.Equal(ProbeStatus.Ok, result.Status);
    }

    [Fact]
    public async Task An_error_answer_is_reported_as_such()
    {
        var result = await ServiceProbe.ProbeAsync(new FakeDictionary(_ => throw new TranslationException("Fake: ошибка сервера (500).")));
        Assert.Equal(ProbeStatus.Error, result.Status);
    }

    [Fact]
    public async Task No_connection_means_not_responding()
    {
        var result = await ServiceProbe.ProbeAsync(new FakeDictionary(_ =>
            throw new TranslationException("Fake: нет соединения с сервером.", new System.Net.Sockets.SocketException())));
        Assert.Equal(ProbeStatus.NotResponding, result.Status);
    }
}

public class LookalikeLanguageTests
{
    [Theory]
    [InlineData("uk", "ru", true)]   // «холодильник» taken for Ukrainian
    [InlineData("bg", "ru", true)]
    [InlineData("ru", "ru", false)]
    [InlineData("en", "ru", false)]
    [InlineData("de", "en", false)]  // Latin script: detection is trusted
    public void Spots_a_related_language_in_the_same_script(string detected, string main, bool expected) =>
        Assert.Equal(expected, DirectionResolver.IsLookalike(detected, main));
}

public class WiktionaryDictionaryTests
{
    // Shortened from a real answer for "soup": two etymologies give two "Verb" entries.
    private const string Soup = """
        {"en":[
          {"partOfSpeech":"Noun","language":"English","definitions":[
            {"definition":"<span class=\"usage-label-sense\"></span>"},
            {"definition":"Any of various dishes commonly made by combining liquids, such as <a href=\"/wiki/water\">water</a> or stock.",
             "parsedExamples":[{"example":"Pho is a traditional Vietnamese <b>soup</b>."}],"examples":["Pho is a traditional Vietnamese <b>soup</b>."]},
            {"definition":"A serving of such a dish, typically in a bowl."}]},
          {"partOfSpeech":"Verb","language":"English","definitions":[{"definition":"To feed: to provide with soup or a meal."}]},
          {"partOfSpeech":"Verb","language":"English","definitions":[{"definition":"Alternative form of sup."}]}],
         "fr":[{"partOfSpeech":"Noun","language":"French","definitions":[{"definition":"a French meaning"}]}]}
        """;

    [Fact]
    public void Reads_definitions_of_the_words_language_only()
    {
        var result = WiktionaryDictionary.Parse(Soup, "soup", "en", "ru");

        Assert.Equal(["noun", "verb"], result.Definitions.Select(g => g.PartOfSpeech));
        Assert.DoesNotContain(result.Definitions.SelectMany(g => g.Definitions), d => d.Text == "a French meaning");
        Assert.Empty(result.Groups);
    }

    [Fact]
    public void Skips_empty_definitions_and_strips_markup()
    {
        var nouns = WiktionaryDictionary.Parse(Soup, "soup", "en", "ru").Definitions[0].Definitions;

        Assert.Equal(2, nouns.Count);
        Assert.Equal("Any of various dishes commonly made by combining liquids, such as water or stock.", nouns[0].Text);
        Assert.Equal("Pho is a traditional Vietnamese soup.", nouns[0].Example);
        Assert.Null(nouns[1].Example);
    }

    [Fact]
    public void Merges_entries_with_the_same_part_of_speech()
    {
        var verbs = WiktionaryDictionary.Parse(Soup, "soup", "en", "ru").Definitions[1].Definitions;
        Assert.Equal(["To feed: to provide with soup or a meal.", "Alternative form of sup."], verbs.Select(d => d.Text));
    }

    [Fact]
    public void A_word_not_in_the_language_gives_an_empty_result() =>
        Assert.True(WiktionaryDictionary.Parse(Soup, "soup", "de", "ru").IsEmpty);
}
