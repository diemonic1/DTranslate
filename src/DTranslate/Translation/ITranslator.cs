namespace DTranslate.Translation;

public sealed record TranslationResult(string Text, string? DetectedLanguage);

/// <summary>A translation failure with a message that can be shown to the user as is.</summary>
public sealed class TranslationException(string message, Exception? inner = null) : Exception(message, inner);

public interface ITranslator
{
    string Name { get; }

    /// <param name="source">Source language code, or null to detect it.</param>
    Task<TranslationResult> TranslateAsync(string text, string? source, string target, CancellationToken ct);
}
