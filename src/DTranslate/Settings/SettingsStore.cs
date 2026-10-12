using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using DTranslate.Util;
using Microsoft.Win32;

namespace DTranslate.Settings;

/// <summary>
/// Loads and saves <see cref="AppSettings"/> in the registry, under
/// <c>HKEY_CURRENT_USER\Software\DTranslate</c>: one value per setting, readable in regedit.
/// </summary>
/// <remarks>
/// The registry rather than a file: no files lying around, no write access needed next to the exe
/// (it is installed in Program Files), and updates never touch it.
/// </remarks>
internal sealed class SettingsStore
{
    public const string DefaultKeyPath = @"Software\DTranslate";

    private readonly string _keyPath;

    /// <param name="keyPath">Key under HKEY_CURRENT_USER (tests use their own).</param>
    internal SettingsStore(string keyPath = DefaultKeyPath)
    {
        _keyPath = keyPath;
        Current = Load();
    }

    /// <summary>Where the diagnostic log goes: <c>%LOCALAPPDATA%\DTranslate</c>.</summary>
    public static string LogDirectory
    {
        get
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DTranslate");
            Directory.CreateDirectory(directory);
            return directory;
        }
    }

    public AppSettings Current { get; private set; }

    /// <summary>
    /// Registry value set once, when the first launch has shown the settings and the note about the
    /// tray. Not a setting: it is never written again, so deleting it (or setting it to 0) shows
    /// the first-launch welcome once more.
    /// </summary>
    public const string FirstRunValue = "FirstRunCompleted";

    public bool IsFirstRun
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(_keyPath);
                return key?.GetValue(FirstRunValue) is not int done || done == 0;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return false;
            }
        }
    }

    public void MarkFirstRunDone()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(_keyPath);
            key.SetValue(FirstRunValue, 1, RegistryValueKind.DWord);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Error("The first launch could not be recorded in the registry", e);
        }
    }

    /// <summary>Raised after every successful <see cref="Update"/>.</summary>
    public event Action<AppSettings>? Changed;

    public void Update(Action<AppSettings> change)
    {
        var next = Current.Clone();
        change(next);
        Current = next;
        Save();
        Changed?.Invoke(next);
    }

    private static JsonTypeInfo<AppSettings> TypeInfo => SettingsJsonContext.Default.AppSettings;

    private AppSettings Load()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(_keyPath);
            if (key is not null) return Read(key);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or JsonException)
        {
            Log.Error("Settings could not be read from the registry, using defaults", e);
        }
        return new AppSettings();
    }

    /// <summary>Builds the settings from the key's values; missing or broken ones keep their defaults.</summary>
    private static AppSettings Read(RegistryKey key)
    {
        var json = new JsonObject();
        foreach (var property in TypeInfo.Properties)
        {
            var value = key.GetValue(property.Name);
            if (value is null) continue;
            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            JsonNode? node = (type, value) switch
            {
                (_, int number) when type == typeof(bool) => JsonValue.Create(number != 0),
                (_, int number) when type == typeof(int) || type == typeof(double) => JsonValue.Create(number),
                (_, string text) when type == typeof(double) &&
                    double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var real) => JsonValue.Create(real),
                (_, string text) when type == typeof(string) || type.IsEnum => JsonValue.Create(text),
                _ => null,
            };
            if (node is not null) json[property.Name] = node;
        }
        return json.Deserialize(TypeInfo) ?? new AppSettings();
    }

    private void Save()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(_keyPath);
            var element = JsonSerializer.SerializeToElement(Current, TypeInfo);
            foreach (var property in element.EnumerateObject())
            {
                switch (property.Value.ValueKind)
                {
                    case JsonValueKind.True or JsonValueKind.False:
                        key.SetValue(property.Name, property.Value.GetBoolean() ? 1 : 0, RegistryValueKind.DWord);
                        break;
                    case JsonValueKind.Number when property.Value.TryGetInt32(out var number):
                        key.SetValue(property.Name, number, RegistryValueKind.DWord);
                        break;
                    case JsonValueKind.Number:
                        key.SetValue(property.Name, property.Value.GetDouble().ToString(CultureInfo.InvariantCulture), RegistryValueKind.String);
                        break;
                    case JsonValueKind.String:
                        key.SetValue(property.Name, property.Value.GetString() ?? "", RegistryValueKind.String);
                        break;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Error("Settings could not be saved to the registry", e);
        }
    }
}
