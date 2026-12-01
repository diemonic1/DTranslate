using DTranslate.Input;
using DTranslate.Layout;
using DTranslate.Native;
using DTranslate.Translation;
using DTranslate.Util;
using DTranslate.Views;
using DTranslate.Localization;

namespace DTranslate;

/// <summary>What each global shortcut does.</summary>
internal sealed class Actions
{
    private readonly ClipboardService _clipboard;
    private readonly TranslationService _translations;
    private readonly Settings.SettingsStore _settings;
    private readonly TrayIcon _tray;
    private TranslationPopup? _popup;
    private LoadingBar? _loading;
    private bool _running;

    /// <summary>Layout fixes of longer texts show the loading bar.</summary>
    private const int LongLayoutText = 10;

    public Actions(ClipboardService clipboard, TranslationService translations, Settings.SettingsStore settings, TrayIcon tray)
    {
        _clipboard = clipboard;
        _translations = translations;
        _settings = settings;
        _tray = tray;
    }

    public void AttachViews(TranslationPopup popup, LoadingBar loading)
    {
        _popup = popup;
        _loading = loading;
    }

    public async void Run(HotkeyAction action, HotkeyGesture trigger)
    {
        // At once, while the user still holds the keys: a lone Alt release would open menus.
        KeyboardInjector.MaskModifierRelease(trigger);
        // One shortcut at a time: they all go through the clipboard.
        if (_running)
        {
            Log.Info($"{action}: ignored, the previous shortcut is still running");
            return;
        }
        _running = true;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var stats = Log.IsEnabled ? ProcessStats.Take(withHardFaults: true) : default;
        Log.Info($"{action}: started, foreground window {Log.Window(Win32.GetForegroundWindow())}");
        try
        {
            switch (action)
            {
                case HotkeyAction.ShowTranslation: await ShowTranslationAsync(trigger); break;
                case HotkeyAction.Replace: await ReplaceAsync(trigger); break;
                case HotkeyAction.FixLayout: await FixLayoutAsync(trigger); break;
            }
        }
        catch (Exception e)
        {
            Log.Error($"{action} failed", e);
        }
        finally
        {
            _running = false;
            if (Log.IsEnabled) Log.Info($"{action}: finished in {watch.ElapsedMilliseconds} ms; {ProcessStats.Take(withHardFaults: true).Since(stats)}");
        }
    }

    private async Task ShowTranslationAsync(HotkeyGesture trigger)
    {
        var source = Win32.GetForegroundWindow();
        var text = await _clipboard.CaptureSelectionAsync(trigger);
        if (text is null)
        {
            _popup?.ShowMessage(Loc.T("actions.noSelection"));
            return;
        }

        // Asked right away and in parallel with the translation, which almost always takes longer,
        // so finding the text costs nothing. Programs that cannot say fall back to the cursor.
        var locating = _settings.Current.PopupPlacement == Settings.PopupPlacement.AboveText
            ? SelectionLocator.LocateAsync()
            : Task.FromResult<Win32.RECT?>(null);

        var translator = _settings.Current.Translator;
        try
        {
            var outcome = await TranslateWithIndicatorAsync(text, translator);
            var bounds = await locating;
            Log.Info("Showing the translation popup");
            _popup?.ShowResult(text, outcome, source, bounds);
        }
        catch (TranslationException e)
        {
            Log.Error("Translation failed", e);
            _popup?.ShowError(text, e.Message, translator, source, await locating);
        }
    }

    /// <summary>
    /// Translates, showing the loading bar under the cursor while waiting. A cached translation
    /// comes back at once and shows no bar.
    /// </summary>
    private async Task<TranslationOutcome> TranslateWithIndicatorAsync(string text, Settings.TranslatorKind translator)
    {
        if (_translations.FromCache(text) is { } cached)
        {
            Log.Info("Translation found in the cache, no loading bar");
            return cached;
        }
        var watch = System.Diagnostics.Stopwatch.StartNew();
        _loading?.Start();
        Log.Info($"Loading bar shown in {watch.ElapsedMilliseconds} ms; translating {text.Length} chars with {translator}");
        // The first translation after Windows starts can take seconds; this says on what.
        var waiting = WaitReporter.Start("Translation");
        try
        {
            return await _translations.TranslateAsync(text, translator, CancellationToken.None);
        }
        finally
        {
            waiting?.Dispose();
            _loading?.Stop();
            Log.Info($"Loading bar hidden after {watch.ElapsedMilliseconds} ms");
        }
    }

    private async Task ReplaceAsync(HotkeyGesture trigger)
    {
        var source = Win32.GetForegroundWindow();
        var text = await _clipboard.CaptureSelectionAsync(trigger);
        if (text is null)
        {
            Report("DTranslate", Loc.T("actions.noSelectionShort"));
            return;
        }

        TranslationOutcome outcome;
        using var clicks = new ClickWatcher();
        try
        {
            outcome = await TranslateWithIndicatorAsync(text, _settings.Current.Translator);
        }
        catch (TranslationException e)
        {
            Report(Loc.T("actions.translationFailed"), e.Message);
            return;
        }

        // A click while waiting has moved the caret and dropped the selection: pasting now would
        // put the translation next to the text. Show it instead; the popup can still replace.
        if (clicks.Clicked)
        {
            Log.Info("Replace: the mouse was clicked while translating, showing the popup instead of pasting");
            _popup?.ShowResult(text, outcome, source);
            return;
        }

        if (await PasteIntoAsync(source, TranslationService.KeepSurroundingWhitespace(text, outcome.Text), trigger))
            CopyAfterReplace(outcome.Text);
    }

    /// <summary>
    /// With «Копировать перевод в буфер обмена при замене» on, the translation stays on the
    /// clipboard after a replacement instead of what was there before.
    /// </summary>
    private void CopyAfterReplace(string translation)
    {
        if (_settings.Current.CopyOnReplace) _clipboard.SetText(translation.Trim());
    }

    private async Task FixLayoutAsync(HotkeyGesture trigger)
    {
        var source = Win32.GetForegroundWindow();
        var text = await _clipboard.CaptureSelectionAsync(trigger);
        if (text is null) return;

        var conversion = LayoutConverter.Convert(text);
        Log.Info($"Layout fix: {text.Length} chars, {conversion.Direction}");
        // Pasting a long text back takes a noticeable moment; show that something is happening.
        var showProgress = text.Length > LongLayoutText;
        if (showProgress) _loading?.Start();
        try
        {
            if (await PasteIntoAsync(source, conversion.Text, trigger))
                SystemLayout.SwitchTo(source, conversion.Direction);
        }
        finally
        {
            if (showProgress) _loading?.Stop();
        }
    }

    /// <summary>Used by the popup's «Заменить» button.</summary>
    public async Task ReplaceFromPopupAsync(nint source, string text)
    {
        if (_running) return;
        _running = true;
        try
        {
            if (await PasteIntoAsync(source, text, default)) CopyAfterReplace(text);
        }
        finally
        {
            _running = false;
        }
    }

    public bool Copy(string text) => _clipboard.SetText(text);

    /// <summary>
    /// Tells the user about a problem: as a tray notification, or, when the tray icon is hidden
    /// (no icon, no notifications), in the translation popup next to the cursor.
    /// </summary>
    public void Report(string title, string message)
    {
        if (_tray.IsVisible) _tray.Notify(title, message);
        else _popup?.ShowMessage(message);
    }

    /// <summary>Brings <paramref name="window"/> back to the front if needed, then pastes into it.</summary>
    private async Task<bool> PasteIntoAsync(nint window, string text, HotkeyGesture trigger)
    {
        if (window != 0 && Win32.IsWindow(window) && Win32.GetForegroundWindow() != window)
        {
            Win32.ForceForeground(window);
            for (var i = 0; i < 20 && Win32.GetForegroundWindow() != window; i++) await Task.Delay(10);
            if (Win32.GetForegroundWindow() != window)
            {
                Report("DTranslate", Loc.T("actions.cannotReturn"));
                return false;
            }
            await Task.Delay(30); // let the target restore its caret and selection
        }
        switch (await _clipboard.PasteAsync(text, trigger))
        {
            case ClipboardService.PasteResult.Pasted:
                return true;
            case ClipboardService.PasteResult.LeftOnClipboard:
                Report("DTranslate", Loc.T("actions.pasteRejected"));
                return false;
            default:
                return false;
        }
    }
}
