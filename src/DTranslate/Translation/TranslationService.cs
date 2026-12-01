using System.Diagnostics;
using DTranslate.Settings;
using DTranslate.Util;

namespace DTranslate.Translation;

public sealed record TranslationOutcome(string Text, string? Source, string Target, string TranslatorName, bool FromCache = false);

/// <summary>Translates with automatic direction, using whichever translator is asked for.</summary>
internal sealed class TranslationService
{
    private readonly SettingsStore _settings;
    private readonly GoogleTranslator _google = new();
    private readonly DeepLTranslator _deepL;
    private readonly TranslationCache _cache = new();

    public TranslationService(SettingsStore settings)
    {
        _settings = settings;
        _deepL = new DeepLTranslator(() => _settings.Current.DeepLApiKey);
    }

    public DeepLTranslator DeepL => _deepL;

    public ITranslator Get(TranslatorKind kind) => kind == TranslatorKind.DeepL ? _deepL : _google;

    public void WarmUp(TranslatorKind kind) =>
        Http.Warm(kind == TranslatorKind.DeepL ? DeepLTranslator.WebEndpoint : GoogleTranslator.PrimaryHost);

    /// <summary>A recent translation of <paramref name="text"/>, in either direction, or null.</summary>
    public TranslationOutcome? FromCache(string text) => _cache.Find(text);

    /// <param name="useCache">False to always ask the translator (switching translators in the popup).</param>
    public async Task<TranslationOutcome> TranslateAsync(string text, TranslatorKind kind, CancellationToken ct, bool useCache = true)
    {
        if (useCache && _cache.Find(text) is { } cached)
        {
            Log.Info("Translation served from cache");
            return cached;
        }

        var settings = _settings.Current;
        var translator = Get(kind);
        var trimmed = text.Trim();
        var watch = Stopwatch.StartNew();

        var target = DirectionResolver.GuessTarget(trimmed, settings.MainLanguage, settings.AlternateLanguage);
        var result = await translator.TranslateAsync(trimmed, null, target, ct);
        Log.Info($"{translator.Name}: parsed, back on the UI thread at {watch.ElapsedMilliseconds} ms");

        // The guess was wrong (e.g. Ukrainian text taken for Russian): ask again with the right target.
        // On its own a word is often taken for a related language in the same script: a Russian
        // word that is also Ukrainian comes back as Ukrainian. Then the local guess is trusted.
        if (result.DetectedLanguage is { } lookalike && Dictionaries.DictionaryText.IsSingleWord(trimmed) &&
            DirectionResolver.LooksLike(trimmed, settings.MainLanguage) &&
            DirectionResolver.IsLookalike(lookalike, settings.MainLanguage))
        {
            result = result with { DetectedLanguage = Languages.Base(settings.MainLanguage) };
        }
        else if (result.DetectedLanguage is { } detected)
        {
            var required = DirectionResolver.RequiredTarget(detected, settings.MainLanguage, settings.AlternateLanguage);
            if (!Languages.Same(required, target))
            {
                target = required;
                result = await translator.TranslateAsync(trimmed, detected, target, ct);
                result = result with { DetectedLanguage = detected };
            }
        }

        Log.Info($"{translator.Name}: {result.DetectedLanguage ?? "?"} -> {target} in {watch.ElapsedMilliseconds} ms");
        var outcome = new TranslationOutcome(result.Text.Trim(), result.DetectedLanguage, target, translator.Name);
        _cache.Add(trimmed, outcome);
        return outcome;
    }

    /// <summary>
    /// Translates in a direction the user picked in the popup: <paramref name="source"/> null means
    /// detect it, <paramref name="target"/> null means the usual target for that source. Not cached:
    /// the choice is for this popup only, and the next translation of the same text is automatic again.
    /// </summary>
    public async Task<TranslationOutcome> TranslateInDirectionAsync(string text, TranslatorKind kind, string? source, string? target, CancellationToken ct)
    {
        var settings = _settings.Current;
        var translator = Get(kind);
        var trimmed = text.Trim();
        var watch = Stopwatch.StartNew();

        target ??= source is not null
            ? DirectionResolver.RequiredTarget(source, settings.MainLanguage, settings.AlternateLanguage)
            : DirectionResolver.GuessTarget(trimmed, settings.MainLanguage, settings.AlternateLanguage);
        var result = await translator.TranslateAsync(trimmed, source, target, ct);
        var detected = source ?? result.DetectedLanguage;
        Log.Info($"{translator.Name}: {detected ?? "?"} -> {target} (chosen in the popup) in {watch.ElapsedMilliseconds} ms");
        return new TranslationOutcome(result.Text.Trim(), detected, target, translator.Name);
    }

    /// <summary>
    /// Wraps a translation in the whitespace the original selection had, so replacing
    /// "word " keeps the trailing space and a line keeps its line break.
    /// </summary>
    public static string KeepSurroundingWhitespace(string original, string translation)
    {
        var start = original.Length - original.TrimStart().Length;
        var end = original.Length - original.TrimEnd().Length;
        if (start == original.Length) return translation;
        return original[..start] + translation.Trim() + original[(original.Length - end)..];
    }
}
