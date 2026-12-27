using System.Diagnostics;
using System.Windows;
using DTranslate.Input;
using DTranslate.Native;
using DTranslate.Settings;
using DTranslate.Translation;
using DTranslate.Updates;
using DTranslate.Util;
using DTranslate.Views;
using DTranslate.Localization;

namespace DTranslate;

/// <summary>
/// Starts in the background: in the tray, or with no icon at all when that is turned on.
/// Everything visible — the translation popup and the settings — is opened from a shortcut,
/// from the tray menu, or (settings) by starting the exe again.
/// </summary>
public partial class App : Application
{
    private const string InstanceName = "DTranslate.SingleInstance";
    private const string ActivateEventName = "DTranslate.OpenSettings";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _activateEvent;
    private RegisteredWaitHandle? _activateWait;

    private SettingsStore _settings = null!;
    private HostWindow _host = null!;
    private TrayIcon _tray = null!;
    private HotkeyService _hotkeys = null!;
    private TranslationService _translations = null!;
    private Dictionaries.DictionaryService _dictionaries = null!;
    private TranslationPopup _popup = null!;
    private LoadingBar _loading = null!;
    private UpdateService _updates = null!;
    private SettingsWindow? _settingsWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        var watch = Stopwatch.StartNew();
        var step = Stopwatch.StartNew();
        base.OnStartup(e);

        Updater.WaitForPreviousVersion();
        if (!ClaimSingleInstance())
        {
            Shutdown();
            return;
        }

        _settings = new SettingsStore();
        ApplyLogSetting(_settings.Current);
        if (e.Args.Contains("--log", StringComparer.OrdinalIgnoreCase)) Log.Enable(SettingsStore.LogDirectory);
        var processStart = Process.GetCurrentProcess().StartTime;
        Log.Info($"Startup: process started at {Log.Time(processStart)}, OnStartup reached {(DateTime.Now - processStart).TotalMilliseconds:F0} ms later " +
                 $"(runtime and WPF loading); Windows up {Log.FormatUptime()}; args: [{string.Join(" ", e.Args)}]");
        void Step(string name)
        {
            Log.Info($"Startup: {name} in {step.ElapsedMilliseconds} ms");
            step.Restart();
        }
        Step("single instance and settings");
        UiWatchdog.Start(Dispatcher);

        // A tray app has no window to show a crash in; log it and keep running.
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Info($"Unhandled error: {args.Exception}");
            args.Handled = true;
        };
        // Before any window or message: everything is created in the interface language.
        Loc.Apply(_settings.Current.InterfaceLanguage);
        Step("interface language");
        ApplyTheme(_settings.Current.Theme);
        ServiceIcon.Colored = _settings.Current.ColoredServiceIcons;
        Step("theme");

        _host = new HostWindow();
        // The autorun launcher may start the exe hidden (SW_HIDE). Windows applies that to the first
        // ShowWindow of the process, which would otherwise be the popup's warm-up below: it would
        // stay hidden and never render. Spend it on the host window, which is never shown anyway.
        Win32.ShowWindow(_host.Handle, Win32.SW_HIDE);
        _tray = new TrayIcon(_host);
        _tray.SettingsRequested += OpenSettings;
        _tray.ExitRequested += () => Shutdown();
        Step("host window and tray icon");

        _translations = new TranslationService(_settings);
        Actions? actionsRef = null;
        _translations.DeepL.KeyRejected += () => Dispatcher.BeginInvoke(() =>
            actionsRef?.Report("DeepL", Loc.T("tray.deeplKeyRejected")));
        _translations.WarmUp(_settings.Current.Translator);
        _dictionaries = new Dictionaries.DictionaryService();
        Dictionaries.DictionaryService.WarmUp(_settings.Current.Dictionary);
        Step("translation services");

        var clipboard = new ClipboardService(_host);
        var actions = actionsRef = new Actions(clipboard, _translations, _settings, _tray);
        _popup = new TranslationPopup(_translations, _dictionaries, _settings, actions.ReplaceFromPopupAsync, actions.Copy, OpenSettings);
        Step("translation popup created");
        _loading = new LoadingBar();
        _loading.SetColor(_settings.Current.LoadingBarColor);
        actions.AttachViews(_popup, _loading);
        Step("loading bar created");

        _hotkeys = new HotkeyService(_host);
        _hotkeys.Pressed += actions.Run;
        _settings.Changed += OnSettingsChanged;
        _updates = new UpdateService(_settings, () => Shutdown());
        Log.Info($"Started in {watch.ElapsedMilliseconds} ms (since process start {SinceProcessStart():F0} ms)");

        _ = WarmUpAndGoLiveAsync();
    }

    private static double SinceProcessStart() => (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds;

    /// <summary>The setting «Вести лог рядом с exe» (a --log given at start stays on regardless).</summary>
    private void ApplyLogSetting(AppSettings settings)
    {
        if (settings.WriteLogNextToExe) Log.Enable(Log.ExeDirectory);
        else if (Log.FilePath is { } path && Path.GetDirectoryName(path) == Log.ExeDirectory) Log.Disable();
    }

    /// <summary>
    /// Initializes everything the shortcuts need, and only then registers them and shows the tray
    /// icon. Right after Windows starts all of this is read from a busy disk and takes seconds; a
    /// shortcut registered earlier would wait in the queue all that time, with no loading bar, while
    /// the tray icon already said the app was ready.
    /// </summary>
    private async Task WarmUpAndGoLiveAsync()
    {
        var watch = Stopwatch.StartNew();
        try
        {
            SelectionLocator.Warm();
            var code = Task.Run(WarmUpShortcutCode);
            // Not awaited: the shortcuts do not need it, it only must be done before Defender
            // updates (see AssemblyPreloader).
            _ = Task.Run(AssemblyPreloader.Run);
            await _popup.PrewarmAsync();
            Log.Info($"Warm-up: popup rendered in {watch.ElapsedMilliseconds} ms");
            await _loading.PrewarmAsync();
            Log.Info($"Warm-up: loading bar rendered at {watch.ElapsedMilliseconds} ms");
            await code;
            Log.Info($"Warmed up in {watch.ElapsedMilliseconds} ms");
        }
        catch (Exception e)
        {
            Log.Error("Warm-up failed", e);
        }

        if (!_settings.Current.HideTrayIcon) _tray.Show();
        Log.Info($"Tray icon {(_tray.IsVisible ? "shown" : "hidden by the setting")}");
        var failed = ApplyHotkeys();
        if (failed.Count > 0)
        {
            if (_tray.IsVisible)
                _tray.Notify(Loc.T("tray.hotkeysFailedTitle"), Loc.T("tray.hotkeysFailedText", string.Join(", ", failed)));
            else
                // Without an icon there is nowhere to say it; the settings show which ones failed.
                OpenSettings();
        }
        if (_settings.IsFirstRun) WelcomeFirstRun();
        _ = _updates.CheckAtStartupAsync();
        Log.Info($"Ready in {SinceProcessStart():F0} ms since process start; Windows up {Log.FormatUptime()}");
    }

    /// <summary>
    /// Runs the code behind the shortcuts once, so its pages and tables are loaded from the exe
    /// now rather than on the first press.
    /// </summary>
    private void WarmUpShortcutCode()
    {
        var watch = Stopwatch.StartNew();
        var s = _settings.Current;
        Layout.LayoutConverter.Convert("ghbdtn");
        DirectionResolver.GuessTarget("warm-up", s.MainLanguage, s.AlternateLanguage);
        TranslationService.KeepSurroundingWhitespace(" warm-up ", "warm-up");
        KeyboardInjector.IsDown(Win32.VK_SHIFT);
        Log.Info($"Warm-up: shortcut code in {watch.ElapsedMilliseconds} ms");
    }

    private List<string> ApplyHotkeys()
    {
        var s = _settings.Current;
        var gestures = new Dictionary<HotkeyAction, HotkeyGesture>
        {
            [HotkeyAction.ShowTranslation] = HotkeyGesture.Parse(s.ShowTranslationHotkey),
            [HotkeyAction.Replace] = HotkeyGesture.Parse(s.ReplaceHotkey),
            [HotkeyAction.FixLayout] = HotkeyGesture.Parse(s.FixLayoutHotkey),
        };
        return _hotkeys.Apply(gestures).Select(a => gestures[a].ToString()).ToList();
    }

    private void OnSettingsChanged(AppSettings settings)
    {
        ApplyLogSetting(settings);
        Loc.Apply(settings.InterfaceLanguage);
        ApplyHotkeys();
        ApplyTheme(settings.Theme);
        ServiceIcon.Colored = settings.ColoredServiceIcons;
        _loading.SetColor(settings.LoadingBarColor);
        if (settings.HideTrayIcon) _tray.Hide();
        else _tray.Show();
    }

    private ThemeKind? _appliedTheme;

    private void ApplyTheme(ThemeKind theme)
    {
        if (_appliedTheme == theme) return;
        _appliedTheme = theme;
        ThemeMode = theme switch
        {
            ThemeKind.Light => ThemeMode.Light,
            ThemeKind.Dark => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
    }

    /// <summary>
    /// The first launch: the settings open by themselves, saying that the program now lives in the
    /// tray, and the tray icon says so too. Recorded once, so it never happens again.
    /// </summary>
    private void WelcomeFirstRun()
    {
        OpenSettings(firstRun: true);
        if (_tray.IsVisible)
        {
            var hotkey = HotkeyGesture.Parse(_settings.Current.ShowTranslationHotkey);
            _tray.Notify(Loc.T("firstRun.trayTitle"), Loc.T("firstRun.trayText", hotkey.IsEmpty ? "—" : hotkey.ToString()));
        }
        _settings.MarkFirstRunDone();
        Log.Info("First launch: settings and the tray note shown");
    }

    private void OpenSettings() => OpenSettings(firstRun: false);

    private void OpenSettings(bool firstRun)
    {
        Log.Info($"Settings window requested{(_settingsWindow is null ? "" : " (already open)")}");
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(_settings, _hotkeys, _translations, _dictionaries, _updates, () => Shutdown(), firstRun);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
        }
        if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
        Win32.ForceForeground(new System.Windows.Interop.WindowInteropHelper(_settingsWindow).Handle);
        _settingsWindow.Activate();
    }

    /// <summary>
    /// Only one copy runs. Starting it again opens the settings of the running copy instead.
    /// </summary>
    private bool ClaimSingleInstance()
    {
        _instanceMutex = new Mutex(true, InstanceName, out var created);
        if (!created)
        {
            try
            {
                using var signal = EventWaitHandle.OpenExisting(ActivateEventName);
                signal.Set();
            }
            catch (WaitHandleCannotBeOpenedException)
            {
            }
            _instanceMutex.Dispose();
            _instanceMutex = null;
            return false;
        }

        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        _activateWait = ThreadPool.RegisterWaitForSingleObject(_activateEvent,
            (_, _) => Dispatcher.BeginInvoke(() => OpenSettings()), null, Timeout.Infinite, executeOnlyOnce: false);
        return true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _activateWait?.Unregister(null);
        _activateEvent?.Dispose();
        _tray?.Dispose();
        _host?.Dispose();
        if (_instanceMutex is not null)
        {
            _instanceMutex.ReleaseMutex();
            _instanceMutex.Dispose();
        }
        base.OnExit(e);
    }
}
