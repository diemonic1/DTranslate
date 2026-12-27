# Building DTranslate

You need Windows and the .NET 9 SDK or newer.

Run the tests:

```powershell
dotnet test
```

Build the exe:

```powershell
dotnet publish src/DTranslate -c Release -o publish
```

The result is `publish/DTranslate.exe`: a single self-contained file that does not need .NET installed.

## Publishing a release

```powershell
./scripts/publish-release.ps1 -Notes "Faster startup", "Fixed pasting in Word"
```

One command does everything (PowerShell 7, on the `main` branch, with the code committed):

1. Picks the version. The one in `Directory.Build.props` is used if it is not released yet; otherwise the last number is raised by one. Set your own with `-Version 1.3.0`.
2. Runs the tests, builds the exe and packs it into `publish/DTranslate_vX.Y.Z.zip`.
3. Commits the version, if it changed, and pushes `main`.
4. Creates the release as a draft, uploads the zip, verifies its checksum and publishes it.

Other parameters: `-NotesFile notes.md` takes the description from a file, `-DryRun` does everything except committing and publishing. Without a description the script asks for it. Users see the description in the update window, so write about what they will notice.

The script signs in to GitHub the way `git push` does. To use another token, set it in the `GH_TOKEN` variable.

## How updates work

- At startup (if **Update automatically** is on) or from the settings, the app asks the GitHub API for the latest release. Drafts and pre-releases are not offered. The repository must be public.
- If the version in the tag is higher, a window offers to install it. **Later** leaves it until the next start.
- **Install** downloads the first zip of the release into `.dtranslate-update` next to the exe and checks its SHA-256.
- The running exe is renamed to `*.dtranslate-old`, the new one takes its place and is started. If anything fails, the old exe is put back.
- The new version waits for the old one to exit, then deletes what is left of it.

The code is in `src/DTranslate/Updates`.

To test an update without GitHub, build an "old" version that asks a local server:

```powershell
dotnet publish src/DTranslate -c Release -o old -p:Version=1.0.0 -p:UpdateApiUrl=http://127.0.0.1:8765/latest
```

The server must return JSON in the format of the GitHub API (`tag_name`, `published_at`, `body`, and `assets` with `name`, `size`, `digest`, `browser_download_url`) and the zip itself.

## Settings and the log

Settings are stored in the registry, in `HKEY_CURRENT_USER\Software\DTranslate`, one value per setting. To see the first-launch welcome again, delete `FirstRunCompleted` there.

The log contains timings and errors, never the translated text. **Keep a log next to the exe** in the settings writes `dtranslate.log` to the folder of the exe; starting with `--log` writes it to `%LOCALAPPDATA%\DTranslate`. A log over 10 MB is renamed to `dtranslate.old.log`.

Recent translations (the last 20) are cached in memory only, so restarting the program clears them.

## Interface languages

The strings are in `src/DTranslate/Localization/Strings/<code>.json`, one file per language, and are built into the exe. `en.json` is the main one: the tests check that every language has all of its keys and the same `{0}` placeholders.
