using System.Diagnostics;
using System.Globalization;
using System.Windows;
using DTranslate.Localization;
using DTranslate.Updates;
using DTranslate.Util;

namespace DTranslate.Views;

/// <summary>
/// Offers a new version: «Install» downloads it, replaces the exe and restarts the app; «Later»
/// (or closing the window, also during the download) leaves it until the next start.
/// </summary>
public partial class UpdateWindow : Window
{
    private readonly Release _release;
    private readonly Action _exitApp;
    private readonly CancellationTokenSource _cancellation = new();
    private bool _replacing;

    internal UpdateWindow(Release release, Action exitApp)
    {
        _release = release;
        _exitApp = exitApp;
        InitializeComponent();
        FlowDirection = Loc.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        Heading.Text = Loc.T("update.available", release.TagName.TrimStart('v', 'V'));
        Details.Text = Loc.T("update.current", AppVersion.Current);
        if (release.PublishedAt is { } published)
            Details.Text += " · " + Loc.T("update.released", published.LocalDateTime.ToString("d", CultureInfo.GetCultureInfo(Loc.Language)));
        Notes.Text = Release.PlainNotes(release.Body);
        NotesCard.Visibility = Notes.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // The exe is being swapped: a moment that must not be interrupted.
        Closing += (_, e) => e.Cancel = _replacing;
        Closed += (_, _) => _cancellation.Cancel();
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        ErrorPanel.Visibility = Visibility.Collapsed;
        if (_release.Package is not { } package)
        {
            ShowError(Loc.T("update.noPackage"));
            return;
        }

        InstallButton.IsEnabled = false;
        ShowProgress(0);
        ProgressPanel.Visibility = Visibility.Visible;
        var ct = _cancellation.Token;
        try
        {
            var exe = Environment.ProcessPath!;
            // Progress<T> reports on this (UI) thread; whole percents only, not every block.
            var progress = new Progress<int>(ShowProgress);
            var shown = 0;
            var file = await Updater.DownloadAsync(package, Path.GetDirectoryName(exe)!, percent =>
            {
                if ((int)percent == shown) return;
                shown = (int)percent;
                ((IProgress<int>)progress).Report(shown);
            }, ct);
            ct.ThrowIfCancellationRequested();

            _replacing = true;
            LaterButton.IsEnabled = false;
            ProgressText.Text = Loc.T("update.installing");
            Progress.IsIndeterminate = true;
            await Task.Run(() => Updater.Install(file, exe, Updater.CurrentVersion, () => Updater.StartNewVersion(exe)));
            _replacing = false;
            // The new version is already waiting for this one to exit.
            _exitApp();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Log.Info("Update: download cancelled");
        }
        catch (Exception error)
        {
            Log.Error("Update: installation failed", error);
            ShowError(error is UnauthorizedAccessException ? Loc.T("update.noAccess") : Loc.T("update.installFailed", error.Message));
        }
        finally
        {
            _replacing = false;
            Progress.IsIndeterminate = false;
            ProgressPanel.Visibility = Visibility.Collapsed;
            InstallButton.IsEnabled = LaterButton.IsEnabled = true;
        }
    }

    private void ShowProgress(int percent)
    {
        if (_replacing) return; // a late report
        Progress.Value = percent;
        ProgressText.Text = Loc.T("update.downloading", percent);
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorPanel.Visibility = Visibility.Visible;
    }

    private void OpenPage_Click(object sender, RoutedEventArgs e)
    {
        // Only a web page: the address comes from the server.
        var url = _release.PageUrl?.StartsWith("https://", StringComparison.OrdinalIgnoreCase) == true ? _release.PageUrl : Updater.ReleasesUrl;
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
    }

    private void Later_Click(object sender, RoutedEventArgs e) => Close();
}
