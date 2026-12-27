using System.Net.Http;
using System.Windows;
using DTranslate.Localization;
using DTranslate.Settings;
using DTranslate.Util;
using DTranslate.Views;

namespace DTranslate.Updates;

/// <summary>Looks for a new version, at startup or when asked in the settings, and offers it in a window.</summary>
internal sealed class UpdateService(SettingsStore settings, Action exitApp)
{
    // Right after Windows starts the network is often not up yet.
    private const int StartupAttempts = 10;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);

    private UpdateWindow? _window;

    /// <summary>The check at startup: says something only when there is a new version.</summary>
    public async Task CheckAtStartupAsync()
    {
        await Task.Run(() => Updater.CleanUp(Log.ExeDirectory));
        for (var attempt = 1; attempt <= StartupAttempts; attempt++)
        {
            if (!settings.Current.AutoUpdate) return;
            try
            {
                var release = await Updater.QueryLatestAsync();
                Log.Info($"Update: the latest release is {release?.TagName ?? "none"}, running {Updater.CurrentVersion}");
                // It may have been turned off while waiting for the answer.
                if (settings.Current.AutoUpdate && release?.IsNewerThan(Updater.CurrentVersion) == true) Offer(release, activate: false);
                return;
            }
            catch (Exception e)
            {
                Log.Error($"Update: check at startup failed (attempt {attempt})", e);
                // The server did answer (e.g. too many requests): asking again soon will not help.
                if (e is HttpRequestException { StatusCode: not null }) return;
            }
            await Task.Delay(RetryDelay);
        }
    }

    /// <summary>The check asked for in the settings.</summary>
    /// <returns>What to say there; null when a new version was found and offered.</returns>
    public async Task<string?> CheckNowAsync()
    {
        try
        {
            var release = await Updater.QueryLatestAsync();
            if (release?.IsNewerThan(Updater.CurrentVersion) != true) return Loc.T("update.upToDate");
            Offer(release, activate: true);
            return null;
        }
        catch (Exception e)
        {
            Log.Error("Update: check failed", e);
            return Loc.T("update.checkFailed");
        }
    }

    private void Offer(Release release, bool activate)
    {
        if (_window is null)
        {
            // At startup the user may be typing in another program: the window does not take the focus.
            _window = new UpdateWindow(release, exitApp) { ShowActivated = activate };
            _window.Closed += (_, _) => _window = null;
            _window.Show();
        }
        if (activate)
        {
            if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
            _window.Activate();
        }
    }
}
