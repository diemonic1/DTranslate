using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using DTranslate.Localization;
using DTranslate.Translation;
using DTranslate.Util;

namespace DTranslate.Updates;

/// <summary>
/// Updates the app from its GitHub releases. Windows does not let a running exe be overwritten,
/// but lets it be renamed: the old exe is renamed, the new one takes its place and is started, and
/// it deletes the old one once that has exited.
/// </summary>
internal static class Updater
{
    public const string ReleasesUrl = "https://github.com/diemonic1/DTranslate/releases";

    private const string ExeName = "DTranslate.exe";
    private const string WorkDirectory = ".dtranslate-update";
    private const string OldSuffix = ".dtranslate-old";
    private const string WaitForPidVariable = "DTRANSLATE_WAIT_FOR_PID";

    /// <summary>A download that brings nothing for this long has failed.</summary>
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);

    public static Version CurrentVersion { get; } =
        Release.Normalize(typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0));

    /// <summary>Set when the exe is built (see DTranslate.csproj), so an update can be tested against a local server.</summary>
    private static string ApiUrl { get; } =
        typeof(Updater).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "UpdateApiUrl").Value!;

    /// <summary>The latest release, or null when there are none.</summary>
    public static async Task<Release?> QueryLatestAsync(CancellationToken ct = default)
    {
        using var response = await Http.Client.GetAsync(ApiUrl, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync(stream, ReleaseJsonContext.Default.Release, ct).ConfigureAwait(false);
    }

    /// <summary>Downloads the package next to the exe and checks its SHA-256.</summary>
    /// <returns>Path of the downloaded zip.</returns>
    public static async Task<string> DownloadAsync(ReleaseAsset asset, string directory, Action<double> onProgress, CancellationToken ct)
    {
        // Next to the exe: it shows at once whether files there can be changed.
        var work = Path.Combine(directory, WorkDirectory);
        DeleteDirectory(work);
        Directory.CreateDirectory(work);
        var path = Path.Combine(work, "package.zip");

        using var response = await Http.Client.GetAsync(asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength ?? asset.Size;
        await using (var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var output = File.Create(path))
        {
            var buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, ct).AsTask().WaitAsync(StallTimeout, ct).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                done += read;
                if (total > 0) onProgress(Math.Min(100.0, done * 100.0 / total));
            }
        }

        const string prefix = "sha256:";
        if (asset.Digest?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true)
        {
            await using var stream = File.OpenRead(path);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
            if (!hash.Equals(asset.Digest[prefix.Length..], StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(Loc.T("update.badPackage"));
        }
        return path;
    }

    /// <summary>
    /// Puts the exe from the package in place of <paramref name="exePath"/> (whatever the user
    /// named it), then calls <paramref name="onReplaced"/>. If anything fails, the old exe is put back.
    /// </summary>
    public static void Install(string package, string exePath, Version currentVersion, Action? onReplaced = null)
    {
        var unpacked = Path.Combine(Path.GetDirectoryName(package)!, "files");
        DeleteDirectory(unpacked);
        ZipFile.ExtractToDirectory(package, unpacked);

        var newExe = Directory.GetFiles(unpacked, ExeName, SearchOption.AllDirectories).MinBy(f => f.Length);
        if (newExe is null ||
            Release.ParseVersion(FileVersionInfo.GetVersionInfo(newExe).FileVersion) is not { } newVersion ||
            newVersion <= Release.Normalize(currentVersion))
            throw new InvalidDataException(Loc.T("update.badPackage"));

        // .NET loads assemblies from the exe by its path. Once another exe is there, that would read
        // the wrong file, so everything still missing is loaded before.
        AssemblyPreloader.Run();

        var old = $"{exePath}.{DateTime.Now.Ticks}{OldSuffix}";
        File.Move(exePath, old);
        try
        {
            File.Move(newExe, exePath);
            onReplaced?.Invoke();
        }
        catch
        {
            File.Move(old, exePath, overwrite: true);
            throw;
        }
        Log.Info($"Update: {currentVersion} replaced with {newVersion}");
    }

    /// <summary>
    /// Starts the new version with the same arguments. It waits until this process exits; otherwise
    /// it would only open the settings of this one (see App.ClaimSingleInstance).
    /// </summary>
    public static void StartNewVersion(string exePath)
    {
        var start = new ProcessStartInfo(exePath)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(exePath)!,
        };
        foreach (var argument in Environment.GetCommandLineArgs().Skip(1)) start.ArgumentList.Add(argument);
        start.Environment[WaitForPidVariable] = Environment.ProcessId.ToString();
        using var process = Process.Start(start);
    }

    /// <summary>In a version started by an update: waits for the previous one to exit.</summary>
    public static void WaitForPreviousVersion()
    {
        var value = Environment.GetEnvironmentVariable(WaitForPidVariable);
        if (string.IsNullOrEmpty(value)) return;
        Environment.SetEnvironmentVariable(WaitForPidVariable, null);
        try
        {
            using var previous = Process.GetProcessById(int.Parse(value));
            previous.WaitForExit(30000);
        }
        catch (Exception)
        {
            // It has already exited.
        }
    }

    /// <summary>Deletes what an update left next to the exe: the old exe and the download.</summary>
    public static void CleanUp(string directory)
    {
        try
        {
            DeleteDirectory(Path.Combine(directory, WorkDirectory));
            foreach (var file in Directory.GetFiles(directory, "*" + OldSuffix)) File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("Update: leftovers could not be deleted, trying again at the next start", e);
        }
    }

    private static void DeleteDirectory(string directory)
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }
}
