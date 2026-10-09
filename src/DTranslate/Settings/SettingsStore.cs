using System.Text.Json;
using DTranslate.Util;

namespace DTranslate.Settings;

/// <summary>
/// Loads and saves <see cref="AppSettings"/>. The file lives next to the exe so the app stays
/// portable; if that folder is not writable it moves to <c>%APPDATA%\DTranslate</c>.
/// </summary>
internal sealed class SettingsStore
{
    private const string FileName = "settings.json";

    public SettingsStore()
    {
        Directory = PickDirectory();
        FilePath = Path.Combine(Directory, FileName);
        Current = Load();
    }

    public string Directory { get; }
    public string FilePath { get; }
    public AppSettings Current { get; private set; }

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

    private AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                return JsonSerializer.Deserialize(json, SettingsJsonContext.Default.AppSettings) ?? new AppSettings();
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Error("Settings could not be read, using defaults", e);
        }
        return new AppSettings();
    }

    private void Save()
    {
        try
        {
            var json = JsonSerializer.Serialize(Current, SettingsJsonContext.Default.AppSettings);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("Settings could not be saved", e);
        }
    }

    private static string PickDirectory()
    {
        var beside = AppContext.BaseDirectory;
        if (IsWritable(beside)) return beside;

        var roaming = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DTranslate");
        System.IO.Directory.CreateDirectory(roaming);
        return roaming;
    }

    private static bool IsWritable(string directory)
    {
        try
        {
            var probe = Path.Combine(directory, ".write-test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
