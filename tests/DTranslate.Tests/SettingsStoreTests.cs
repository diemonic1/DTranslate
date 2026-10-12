using DTranslate.Settings;
using Microsoft.Win32;

namespace DTranslate.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _key = $@"Software\DTranslate.Tests\{Guid.NewGuid():N}";

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_key, throwOnMissingSubKey: false);
        using var parent = Registry.CurrentUser.OpenSubKey(@"Software\DTranslate.Tests");
        if (parent is { SubKeyCount: 0, ValueCount: 0 })
        {
            parent.Dispose();
            Registry.CurrentUser.DeleteSubKey(@"Software\DTranslate.Tests", throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void Missing_key_gives_defaults()
    {
        var store = new SettingsStore(_key);
        Assert.Equal(new AppSettings().ShowTranslationHotkey, store.Current.ShowTranslationHotkey);
        Assert.Equal(100, store.Current.BackgroundOpacity);
    }

    [Fact]
    public void Settings_survive_a_restart()
    {
        new SettingsStore(_key).Update(s =>
        {
            s.Translator = TranslatorKind.DeepL;
            s.MainLanguage = "de";
            s.PopupFontSize = 15.5;
            s.BackgroundOpacity = 40;
            s.HideTrayIcon = true;
            s.ColoredServiceIcons = false;
            s.ShowDictionary = false;
            s.Dictionary = DictionaryKind.Reverso;
        });

        var loaded = new SettingsStore(_key).Current;
        Assert.Equal(TranslatorKind.DeepL, loaded.Translator);
        Assert.Equal("de", loaded.MainLanguage);
        Assert.Equal(15.5, loaded.PopupFontSize);
        Assert.Equal(40, loaded.BackgroundOpacity);
        Assert.True(loaded.HideTrayIcon);
        Assert.False(loaded.ColoredServiceIcons);
        Assert.False(loaded.ShowDictionary);
        Assert.Equal(DictionaryKind.Reverso, loaded.Dictionary);
    }

    [Fact]
    public void One_value_per_setting_with_readable_types()
    {
        new SettingsStore(_key).Update(s => s.BackgroundOpacity = 70);
        using var key = Registry.CurrentUser.OpenSubKey(_key)!;
        Assert.Equal(RegistryValueKind.DWord, key.GetValueKind("BackgroundOpacity"));
        Assert.Equal(70, key.GetValue("BackgroundOpacity"));
        Assert.Equal(RegistryValueKind.DWord, key.GetValueKind("HideTrayIcon"));
        Assert.Equal("Google", key.GetValue("Translator"));
    }

    [Fact]
    public void Broken_value_keeps_its_default()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(_key))
        {
            key.SetValue("BackgroundOpacity", "много");
            key.SetValue("MainLanguage", "fr");
        }
        var loaded = new SettingsStore(_key).Current;
        Assert.Equal(100, loaded.BackgroundOpacity);
        Assert.Equal("fr", loaded.MainLanguage);
    }

    [Fact]
    public void First_run_is_recorded_once_and_not_by_saving_settings()
    {
        var store = new SettingsStore(_key);
        Assert.True(store.IsFirstRun);
        store.Update(s => s.HideTrayIcon = true);
        Assert.True(store.IsFirstRun);

        store.MarkFirstRunDone();
        Assert.False(new SettingsStore(_key).IsFirstRun);
        using var key = Registry.CurrentUser.OpenSubKey(_key)!;
        Assert.Equal(1, key.GetValue(SettingsStore.FirstRunValue));
    }

    [Fact]
    public void New_settings_default_to_the_system_language_and_no_copy_on_replace()
    {
        var settings = new SettingsStore(_key).Current;
        Assert.Equal("", settings.InterfaceLanguage);
        Assert.False(settings.CopyOnReplace);
    }
}
