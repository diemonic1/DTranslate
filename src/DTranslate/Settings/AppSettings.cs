using System.Text.Json.Serialization;

namespace DTranslate.Settings;

public enum TranslatorKind
{
    Google,
    DeepL,
}

public enum DictionaryKind
{
    Google,
    Reverso,
    Wiktionary,
}

public enum PopupPlacement
{
    /// <summary>Above the selected text, so the popup does not cover it.</summary>
    AboveText,

    /// <summary>Next to the mouse cursor.</summary>
    NearCursor,
}

public enum ThemeKind
{
    System,
    Light,
    Dark,
}

/// <summary>Everything the user can change. Stored as <c>settings.json</c>.</summary>
public sealed class AppSettings
{
    public string ShowTranslationHotkey { get; set; } = "Ctrl+Space";
    public string ReplaceHotkey { get; set; } = "Ctrl+Alt+Space";
    public string FixLayoutHotkey { get; set; } = "Ctrl+Q";

    public TranslatorKind Translator { get; set; } = TranslatorKind.Google;

    /// <summary>Language text is translated into.</summary>
    public string MainLanguage { get; set; } = "ru";

    /// <summary>Language used instead when the text is already in <see cref="MainLanguage"/>.</summary>
    public string AlternateLanguage { get; set; } = "en";

    public string DeepLApiKey { get; set; } = "";

    /// <summary>For a single word, show more translations, definitions and examples under the translation.</summary>
    public bool ShowDictionary { get; set; } = true;

    public DictionaryKind Dictionary { get; set; } = DictionaryKind.Google;

    public ThemeKind Theme { get; set; } = ThemeKind.System;

    public double PopupFontSize { get; set; } = 14;

    /// <summary>Font family of the translation and the dictionary in the popup; empty means the theme's font.</summary>
    public string PopupFontFamily { get; set; } = "";

    public PopupPlacement PopupPlacement { get; set; } = PopupPlacement.AboveText;

    /// <summary>Opacity of the windows' background, 60–100 %. Text and controls always stay opaque.</summary>
    public int BackgroundOpacity { get; set; } = 100;

    public const int MinBackgroundOpacity = 60;

    public static int ClampOpacity(int percent) => Math.Clamp(percent, MinBackgroundOpacity, 100);

    /// <summary>Colour of the loading bar, "#RRGGBB" (white by default); empty means the system accent colour.</summary>
    public string LoadingBarColor { get; set; } = "#FFFFFF";

    /// <summary>Translator logos in colour instead of single-colour.</summary>
    public bool ColoredServiceIcons { get; set; } = true;

    /// <summary>Next to the translator's button in the popup, a button to switch the dictionary.</summary>
    public bool ShowDictionaryButton { get; set; }

    /// <summary>Run with no tray icon at all; settings open by starting the exe again.</summary>
    public bool HideTrayIcon { get; set; }

    /// <summary>Interface language code (<c>ru</c>, <c>en</c>…); empty means the system's.</summary>
    public string InterfaceLanguage { get; set; } = "";

    /// <summary>After replacing the selection with its translation, leave the translation on the clipboard.</summary>
    public bool CopyOnReplace { get; set; }

    /// <summary>Write a detailed diagnostic log, <c>dtranslate.log</c>, next to DTranslate.exe.</summary>
    public bool WriteLogNextToExe { get; set; }

    /// <summary>Look for a new version at startup and offer to install it.</summary>
    public bool AutoUpdate { get; set; } = true;

    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;
