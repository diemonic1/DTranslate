using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using DTranslate.Util;

namespace DTranslate.Localization;

/// <summary>
/// The interface language and its strings. The strings live in <c>Localization/Strings/*.json</c>
/// (one flat file per language) and are built into the exe as resources. A missing string falls
/// back to English, then to the key itself.
/// </summary>
/// <remarks>
/// XAML binds to the indexer through <see cref="TExtension"/> (<c>{loc:T settings.theme}</c>), so a
/// language change updates every open window at once. Code calls <see cref="T(string)"/>.
/// </remarks>
public sealed class Loc : INotifyPropertyChanged
{
    public const string Fallback = "en";

    /// <summary>The interface languages, by number of speakers, each with its name in itself.</summary>
    public static readonly IReadOnlyList<(string Code, string NativeName)> Supported =
    [
        ("en", "English"),
        ("zh", "中文（简体）"),
        ("hi", "हिन्दी"),
        ("es", "Español"),
        ("fr", "Français"),
        ("ar", "العربية"),
        ("bn", "বাংলা"),
        ("pt", "Português"),
        ("ru", "Русский"),
        ("ur", "اردو"),
        ("id", "Bahasa Indonesia"),
        ("de", "Deutsch"),
        ("ja", "日本語"),
        ("tr", "Türkçe"),
        ("ko", "한국어"),
    ];

    public static readonly Loc Instance = new();

    private static IReadOnlyDictionary<string, string> _strings = new Dictionary<string, string>();
    private static IReadOnlyDictionary<string, string>? _english;

    private Loc()
    {
    }

    /// <summary>The language in use: one of <see cref="Supported"/>.</summary>
    public static string Language { get; private set; } = Fallback;

    /// <summary>Arabic and Urdu are written right to left; their windows are mirrored.</summary>
    public static bool IsRightToLeft => Language is "ar" or "ur";

    /// <summary>Raised after <see cref="Apply"/> changed the language, for text set from code.</summary>
    public static event Action? Changed;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>For bindings: <c>Loc.Instance["settings.theme"]</c>.</summary>
    public string this[string key] => T(key);

    public static string T(string key) =>
        _strings.TryGetValue(key, out var text) ? text
        : English.TryGetValue(key, out var english) ? english
        : key;

    public static string T(string key, params object?[] args)
    {
        try
        {
            return string.Format(CultureInfo.CurrentCulture, T(key), args);
        }
        catch (FormatException)
        {
            // A broken translation must not break the window: show the English one.
            return string.Format(CultureInfo.CurrentCulture, English.GetValueOrDefault(key, key), args);
        }
    }

    /// <summary>
    /// The language for the <c>InterfaceLanguage</c> setting: the chosen one, or, when empty, the
    /// system's if the app has it, otherwise English.
    /// </summary>
    public static string Resolve(string? setting) =>
        IsSupported(setting) ? setting!.ToLowerInvariant() : SystemLanguage();

    public static string SystemLanguage() => Normalize(CultureInfo.InstalledUICulture.TwoLetterISOLanguageName);

    /// <summary>A system language as one of <see cref="Supported"/>: Malay reads Indonesian, anything unknown English.</summary>
    internal static string Normalize(string? code)
    {
        var language = (code ?? "").ToLowerInvariant();
        if (language is "ms" or "in") language = "id";
        return IsSupported(language) ? language : Fallback;
    }

    public static bool IsSupported(string? code) =>
        !string.IsNullOrEmpty(code) && Supported.Any(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase));

    public static string NativeName(string code) =>
        Supported.FirstOrDefault(l => l.Code == code).NativeName ?? code;

    /// <summary>Switches the interface to the language the setting calls for.</summary>
    public static void Apply(string? setting)
    {
        var language = Resolve(setting);
        var changed = language != Language || _strings.Count == 0;
        Language = language;
        _strings = Load(language);

        // Language names (Languages.Name) and number formats follow the interface language.
        var culture = CultureInfo.GetCultureInfo(language);
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;

        if (!changed) return;
        Instance.PropertyChanged?.Invoke(Instance, new PropertyChangedEventArgs("Item[]"));
        Changed?.Invoke();
    }

    private static IReadOnlyDictionary<string, string> English => _english ??= Load(Fallback);

    internal static IReadOnlyDictionary<string, string> Load(string language)
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"DTranslate.Strings.{language}.json");
            if (stream is null) return new Dictionary<string, string>();
            return JsonSerializer.Deserialize(stream, LocJsonContext.Default.DictionaryStringString) ?? new Dictionary<string, string>();
        }
        catch (JsonException e)
        {
            Log.Error($"Interface strings for {language} could not be read", e);
            return new Dictionary<string, string>();
        }
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class LocJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
