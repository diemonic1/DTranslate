using System.IO;
using System.IO.Compression;
using System.Text.Json;
using DTranslate.Settings;
using DTranslate.Updates;

namespace DTranslate.Tests;

public sealed class UpdaterTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("dtranslate-tests").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData("v1.2.1", true)]
    [InlineData("1.10.0", true)]
    [InlineData("v1.2.0", false)]
    [InlineData("v1.1.9", false)]
    [InlineData("nightly", false)]
    public void Only_a_higher_version_is_new(string tag, bool expected) =>
        Assert.Equal(expected, new Release { TagName = tag }.IsNewerThan(new Version(1, 2, 0, 0)));

    [Fact]
    public void The_answer_of_GitHub_is_understood()
    {
        var release = JsonSerializer.Deserialize("""
            {"tag_name":"v1.3.0","published_at":"2026-12-27T10:00:00Z","body":"- One\r\n- Two","html_url":"https://x/y","id":5,
             "assets":[{"name":"notes.txt","size":1,"browser_download_url":"https://x/n"},
                       {"name":"DTranslate_v1.3.0.zip","size":9,"digest":"sha256:ab","browser_download_url":"https://x/z"}]}
            """, ReleaseJsonContext.Default.Release)!;
        Assert.Equal(new Version(1, 3, 0, 0), release.Version);
        Assert.Equal("https://x/z", release.Package!.DownloadUrl);
        Assert.Equal("sha256:ab", release.Package.Digest);
        Assert.Equal("• One\n• Two", Release.PlainNotes(release.Body));
    }

    [Fact]
    public void Installing_replaces_the_exe_and_cleaning_up_removes_the_old_one()
    {
        var exe = InstalledExe();
        Updater.Install(Package(), exe, new Version(0, 0, 0, 1));
        Assert.NotEqual("old", File.ReadAllText(exe));
        Assert.Single(Directory.GetFiles(_directory, "*.dtranslate-old"));

        Updater.CleanUp(_directory);
        Assert.Equal([exe], Directory.GetFileSystemEntries(_directory));
    }

    [Fact]
    public void A_failed_start_puts_the_old_exe_back()
    {
        var exe = InstalledExe();
        Assert.Throws<InvalidOperationException>(() =>
            Updater.Install(Package(), exe, new Version(0, 0, 0, 1), () => throw new InvalidOperationException()));
        Assert.Equal("old", File.ReadAllText(exe));
        Assert.Empty(Directory.GetFiles(_directory, "*.dtranslate-old"));
    }

    [Fact]
    public void A_version_that_is_not_newer_is_not_installed()
    {
        var exe = InstalledExe();
        Assert.Throws<InvalidDataException>(() => Updater.Install(Package(), exe, new Version(999, 0)));
        Assert.Equal("old", File.ReadAllText(exe));
    }

    [Fact]
    public void Automatic_updates_are_on_by_default() => Assert.True(new AppSettings().AutoUpdate);

    /// <summary>Under another name, as the user may have renamed it.</summary>
    private string InstalledExe()
    {
        var exe = Path.Combine(_directory, "Translator.exe");
        File.WriteAllText(exe, "old");
        return exe;
    }

    /// <summary>A package with the app's own dll, which has a version, in place of the exe.</summary>
    private string Package()
    {
        var work = Directory.CreateDirectory(Path.Combine(_directory, ".dtranslate-update")).FullName;
        var path = Path.Combine(work, "package.zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        zip.CreateEntryFromFile(typeof(Updater).Assembly.Location, "DTranslate.exe");
        return path;
    }
}
