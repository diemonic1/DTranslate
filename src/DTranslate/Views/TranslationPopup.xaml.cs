using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using DTranslate.Dictionaries;
using DTranslate.Localization;
using DTranslate.Native;
using DTranslate.Settings;
using DTranslate.Translation;
using DTranslate.Util;

namespace DTranslate.Views;

/// <summary>
/// The translation window shown next to the cursor. Created once at startup and only hidden,
/// never closed, so showing it again costs no window creation or first render.
/// </summary>
/// <remarks>
/// The window never takes the focus (WS_EX_NOACTIVATE): the program the text came from stays
/// active and keeps its selection, so «Заменить» pastes over exactly what was selected. Clicks
/// elsewhere and Esc are noticed through <see cref="OutsideInputWatcher"/> instead.
/// </remarks>
public partial class TranslationPopup : Window
{
    private readonly TranslationService _translations;
    private readonly DictionaryService _dictionaries;
    private readonly SettingsStore _settings;
    private readonly Func<nint, string, Task> _replace;
    private readonly Func<string, bool> _copy;
    private readonly Action _openSettings;

    private nint _hwnd;
    private nint _sourceWindow;
    private string _sourceText = "";
    private string? _translation;
    private TranslatorKind _translator;
    private DictionaryKind _dictionary;
    private TranslationOutcome? _outcome;
    private CancellationTokenSource? _pending;
    private CancellationTokenSource? _dictionaryLookup;
    private bool _userMoved;

    // Where the popup belongs, captured when it is shown: the selected text (physical pixels)
    // or, when that is unknown, the cursor. Placement is recomputed from it whenever the size changes.
    private Win32.RECT? _textAnchor;
    private Win32.POINT _cursorAnchor;
    private bool _warming;
    private bool _pinned;

    // The translator menu, created on first use. Response times are measured only when it opens.
    private readonly ServiceEntry<TranslatorKind>[] _services = ServiceEntries.Translators();
    private ContextMenu? _serviceMenu;
    private int _probeRound;

    // The same for the dictionaries, when the setting puts their button in the header.
    private readonly ServiceEntry<DictionaryKind>[] _dictionaryServices = ServiceEntries.Dictionaries();
    private ContextMenu? _dictionaryMenu;
    private int _dictionaryProbeRound;

    // Languages picked in the header for this popup only (null: automatic, as usual). A new text
    // or closing the popup forgets them.
    private string? _sourceOverride;
    private string? _targetOverride;
    private ContextMenu? _languageMenu;

    // Over a fullscreen game the popup is put back on top now and then (see KeepAboveFullScreen).
    private readonly System.Windows.Threading.DispatcherTimer _keepOnTop = new() { Interval = TimeSpan.FromMilliseconds(250) };

    internal TranslationPopup(TranslationService translations, DictionaryService dictionaries, SettingsStore settings,
        Func<nint, string, Task> replace, Func<string, bool> copy, Action openSettings)
    {
        _openSettings = openSettings;
        _translations = translations;
        _dictionaries = dictionaries;
        _settings = settings;
        _replace = replace;
        _copy = copy;
        InitializeComponent();

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            var round = Win32.DWMWCP_ROUND;
            Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
            Win32.AddExStyle(_hwnd, Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW);
            WindowBackdrop.Apply(this, frameOverClient: true);
            WindowBackdrop.OnThemeChanged(this, () => WindowBackdrop.Apply(this, frameOverClient: true));
        };
        SizeChanged += (_, _) =>
        {
            // The translation changes the height; keep the popup clear of the text and on screen.
            if (IsVisible && !_warming && !_userMoved) Reposition();
        };
        _keepOnTop.Tick += (_, _) => RaiseToTop();
        // Text set from code follows a change of the interface language; the XAML follows by itself.
        Loc.Changed += () =>
        {
            foreach (var service in _services) service.Relocalize();
            foreach (var service in _dictionaryServices) service.Relocalize();
            SetPinned(_pinned);
            ShowTranslator();
            ShowDictionaryService();
        };
        ApplyAppearance();
        _settings.Changed += _ =>
        {
            ApplyAppearance();
            ShowDictionaryService();
            // A theme change puts the Fluent backdrop back; this runs after it.
            Dispatcher.BeginInvoke(() => WindowBackdrop.Apply(this, frameOverClient: true));
        };
    }

    /// <summary>
    /// Renders the window once at startup on every monitor, cloaked, so the graphics device, the
    /// rendering pipeline and the XAML are initialized before the first real use (see <see cref="WindowWarmup"/>).
    /// </summary>
    public async Task PrewarmAsync()
    {
        _warming = true;
        ShowStatus("…");
        ShowTranslator();
        try
        {
            await WindowWarmup.RenderOnScreenAsync(this, "popup", UpdateLayout);
        }
        finally
        {
            _warming = false;
        }
    }

    /// <summary>Shows a finished translation of <paramref name="text"/> copied from <paramref name="sourceWindow"/>.</summary>
    internal void ShowResult(string text, TranslationOutcome outcome, nint sourceWindow, Win32.RECT? textBounds = null)
    {
        _textAnchor = textBounds;
        _pending?.Cancel();
        ForgetChosenLanguages();
        _sourceText = text;
        _sourceWindow = sourceWindow;
        _translator = outcome.TranslatorName == "DeepL" ? TranslatorKind.DeepL : TranslatorKind.Google;
        _dictionary = _settings.Current.Dictionary;
        Progress.Visibility = Visibility.Collapsed;
        ActionsPanel.Visibility = Visibility.Visible;
        TranslatorButton.Visibility = Visibility.Visible;
        DisplayOutcome(outcome);
        Present();
    }

    /// <summary>Shows a failed translation, keeping the translator switch to try the other one.</summary>
    internal void ShowError(string text, string message, TranslatorKind translator, nint sourceWindow, Win32.RECT? textBounds = null)
    {
        _textAnchor = textBounds;
        _pending?.Cancel();
        ForgetChosenLanguages();
        _sourceText = text;
        _sourceWindow = sourceWindow;
        _translator = translator;
        _dictionary = _settings.Current.Dictionary;
        Progress.Visibility = Visibility.Collapsed;
        ActionsPanel.Visibility = Visibility.Visible;
        TranslatorButton.Visibility = Visibility.Visible;
        DisplayError(message);
        Present();
    }

    /// <summary>Shows the window with a message instead of a translation.</summary>
    public void ShowMessage(string message)
    {
        _textAnchor = null;
        _pending?.Cancel();
        ForgetChosenLanguages();
        _sourceText = "";
        _translation = null;
        _outcome = null;
        ShowStatus("DTranslate");
        TranslatorButton.Visibility = Visibility.Collapsed;
        DictionaryButton.Visibility = Visibility.Collapsed;
        Progress.Visibility = Visibility.Collapsed;
        ResultBox.Text = message;
        ActionsPanel.Visibility = Visibility.Collapsed;
        HideDictionary();
        Present();
    }

    private void Present()
    {
        var watch = Stopwatch.StartNew();
        var wasVisible = IsVisible;
        // Shown first, then moved: WPF restores its own Left/Top on Show. While hidden the window
        // is parked off-screen (see HidePopup), so nothing flashes at the old position.
        Show();
        if (!wasVisible)
        {
            _userMoved = false;
            Win32.GetCursorPos(out _cursorAnchor);
            UpdateLayout();
            Reposition();
        }
        else if (!_userMoved)
        {
            // Already open (pinned) and shown again for a new text: keep it where the user left it
            // unless it was never moved, then follow the new text.
            Win32.GetCursorPos(out _cursorAnchor);
            Reposition();
        }
        OutsideInputWatcher.Start(OnMouseDownAnywhere, OnEscape, OnCopy);
        KeepAboveFullScreen();
        Win32.GetWindowBand(_hwnd, out var band);
        Log.Info($"Popup shown in {watch.ElapsedMilliseconds} ms, z-order band {band}");
    }

    /// <summary>
    /// Fullscreen games often put their own window back on top of the topmost ones (when they
    /// redraw or regain focus), hiding the popup right after it appeared. While such a window is in
    /// front, the popup claims the top again a few times a second.
    /// </summary>
    /// <remarks>
    /// This works for borderless fullscreen. A game in exclusive fullscreen owns the screen, and no
    /// other window can be shown over it at all.
    /// </remarks>
    private void KeepAboveFullScreen()
    {
        var foreground = Win32.GetForegroundWindow();
        if (foreground != _hwnd && Win32.IsFullScreen(foreground))
        {
            RaiseToTop();
            _keepOnTop.Start();
        }
        else
        {
            _keepOnTop.Stop();
        }
    }

    private void RaiseToTop()
    {
        if (!IsVisible)
        {
            _keepOnTop.Stop();
            return;
        }
        Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
    }

    /// <summary>
    /// A click outside the popup closes it, unless it is pinned; a pinned one drops its selection,
    /// so Ctrl+C belongs to the other program again.
    /// </summary>
    private bool OnMouseDownAnywhere(Win32.POINT point)
    {
        // The open translator menu lies outside the popup; it closes itself on a click elsewhere.
        if (!IsVisible || _serviceMenu?.IsOpen == true || _dictionaryMenu?.IsOpen == true || _languageMenu?.IsOpen == true) return false;
        if (Win32.GetWindowRect(_hwnd, out var rect) &&
            point.X >= rect.Left && point.X < rect.Right && point.Y >= rect.Top && point.Y < rect.Bottom)
            return false;
        ResultBox.ClearSelection();
        if (_pinned) return false;
        HidePopup();
        return true;
    }

    /// <summary>
    /// Ctrl+C copies the part of the text selected in the popup and leaves it open. Without a
    /// selection the keys go on to the program below as usual.
    /// </summary>
    private bool OnCopy()
    {
        if (!IsVisible || !ResultBox.HasSelection) return false;
        var text = ResultBox.SelectedPart;
        Dispatcher.BeginInvoke(() => _copy(text));
        return true;
    }

    /// <summary>Esc closes the popup (pinned or not) and is not passed on to the program below.</summary>
    private bool OnEscape()
    {
        if (!IsVisible) return false;
        Dispatcher.BeginInvoke(HidePopup);
        return true;
    }

    private void DisplayOutcome(TranslationOutcome outcome)
    {
        _translation = outcome.Text;
        _outcome = outcome;
        ShowTranslator();
        ShowDictionaryService();
        SourceLanguageButton.Content = Languages.Name(outcome.Source);
        TargetLanguageButton.Content = Languages.Name(outcome.Target);
        CacheNote.Text = outcome.FromCache ? " · " + Loc.T("popup.fromCache") : "";
        DirectionText.Visibility = Visibility.Collapsed;
        DirectionPanel.Visibility = Visibility.Visible;
        ResultBox.Text = outcome.Text;
        ResultBox.ScrollToHome();
        SetActionsEnabled(true);
        _ = LookUpWordAsync(outcome);
    }

    private void DisplayError(string message)
    {
        _translation = null;
        _outcome = null;
        ShowTranslator();
        ShowDictionaryService();
        ShowStatus(Loc.T("popup.error"));
        ResultBox.Text = message;
        SetActionsEnabled(false);
        HideDictionary();
    }

    // ---- Dictionary -------------------------------------------------------------------------

    /// <summary>
    /// For a single word, asks the dictionary chosen in the settings for more and shows it under
    /// the translation. A failed or empty lookup shows nothing: the translation is there anyway.
    /// </summary>
    private async Task LookUpWordAsync(TranslationOutcome outcome)
    {
        HideDictionary();
        var settings = _settings.Current;
        if (!settings.ShowDictionary || !DictionaryService.IsSingleWord(_sourceText) ||
            string.IsNullOrEmpty(outcome.Target) || Languages.Same(outcome.Source, outcome.Target))
            return;

        var cts = _dictionaryLookup = new CancellationTokenSource();
        try
        {
            var result = await _dictionaries.LookupAsync(_sourceText, outcome.Source, outcome.Target, outcome.Text,
                settings.MainLanguage, _dictionary, cts.Token);
            if (cts.IsCancellationRequested || result.IsEmpty) return;
            ShowDictionary(result, _dictionary);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            Log.Error("Dictionary lookup failed", e);
        }
    }

    private void HideDictionary()
    {
        _dictionaryLookup?.Cancel();
        _dictionaryLookup = null;
        DictionaryPanel.Visibility = Visibility.Collapsed;
        DictionaryContent.Children.Clear();
    }

    private void ShowDictionary(DictionaryResult result, DictionaryKind kind)
    {
        var size = ResultBox.FontSize;
        var small = Math.Max(size - 2, 10);
        var content = DictionaryContent;
        content.Children.Clear();

        // One part of speech for everything (the usual case): named once, next to the first
        // heading, instead of over every list.
        var partsOfSpeech = result.Groups.Select(g => g.PartOfSpeech)
            .Concat(result.Definitions.Select(g => g.PartOfSpeech))
            .Where(p => p.Length > 0)
            .Distinct()
            .ToList();
        var single = partsOfSpeech.Count <= 1;
        var sharedPos = single ? partsOfSpeech.FirstOrDefault() : null;

        if (result.Examples.Count > 0)
        {
            StartSection(Loc.T("popup.examples"), null, small);
            foreach (var example in result.Examples)
            {
                var block = new StackPanel { Margin = new Thickness(0, 2, 0, 4) };
                block.Children.Add(Text(example.Text, small, italic: true));
                if (example.Translation is not null) block.Children.Add(Text(example.Translation, small, secondary: true));
                content.Children.Add(block);
            }
        }

        if (result.Groups.Count > 0)
        {
            StartSection(Loc.T("popup.moreTranslations"), sharedPos, small);
            sharedPos = null;
            foreach (var group in result.Groups)
            {
                if (!single && group.PartOfSpeech.Length > 0) content.Children.Add(PartOfSpeech(DictionaryText.PartOfSpeechName(group.PartOfSpeech), small));
                var grid = new Grid();
                // The words line up in one column across all parts of speech.
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "Word" });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                foreach (var term in group.Terms)
                {
                    grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    var row = grid.RowDefinitions.Count - 1;
                    var word = Text(term.Word, size - 1, margin: new Thickness(0, 1, 16, 1));
                    word.FontWeight = FontWeights.SemiBold;
                    Grid.SetRow(word, row);
                    grid.Children.Add(word);
                    if (term.Reverse.Count == 0) continue;
                    var reverse = Text(string.Join(", ", term.Reverse), small, secondary: true, margin: new Thickness(0, 1, 0, 1));
                    reverse.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetRow(reverse, row);
                    Grid.SetColumn(reverse, 1);
                    grid.Children.Add(reverse);
                }
                content.Children.Add(grid);
            }
        }

        if (result.Definitions.Count > 0)
        {
            StartSection(Loc.T("popup.definitions"), sharedPos, small);
            foreach (var group in result.Definitions)
            {
                if (!single && group.PartOfSpeech.Length > 0) content.Children.Add(PartOfSpeech(DictionaryText.PartOfSpeechName(group.PartOfSpeech), small));
                var number = 0;
                foreach (var definition in group.Definitions)
                {
                    content.Children.Add(Text($"{++number}. {definition.Text}", size - 1, margin: new Thickness(0, 1, 0, 0)));
                    if (definition.Example is not null)
                        content.Children.Add(Text($"«{definition.Example}»", small, secondary: true, italic: true, margin: new Thickness(14, 0, 0, 2)));
                }
            }
        }

        // Where it came from: only a note, so fainter than everything else.
        var source = Text(Loc.T("popup.dictionarySource", _dictionaries.Get(kind).Name, Languages.Name(result.Source), Languages.Name(result.Target)),
            small - 1, secondary: true, margin: new Thickness(0, 10, 0, 0));
        source.Opacity = 0.6;
        content.Children.Add(source);
        DictionaryPanel.Visibility = Visibility.Visible;
    }

    /// <summary>A thin line between sections (not above the first), then the section's title.</summary>
    private void StartSection(string title, string? partOfSpeech, double size)
    {
        var content = DictionaryContent;
        if (content.Children.Count > 0)
        {
            var line = new Border { Height = 1, Margin = new Thickness(0, 8, 0, 8) };
            line.SetResourceReference(Border.BackgroundProperty, "DividerStrokeColorDefaultBrush");
            content.Children.Add(line);
        }

        var heading = Text(title, size, margin: new Thickness(0, 0, 0, 3));
        heading.FontWeight = FontWeights.SemiBold;
        if (!string.IsNullOrEmpty(partOfSpeech))
        {
            // Lower case after the title, except in German, where nouns («Substantiv») keep their capital.
            var name = DictionaryText.PartOfSpeechName(partOfSpeech);
            if (Loc.Language != "de") name = name.ToLower(System.Globalization.CultureInfo.CurrentUICulture);
            var pos = new System.Windows.Documents.Run($" · {name}") { FontWeight = FontWeights.Normal };
            pos.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextFillColorSecondaryBrush");
            heading.Inlines.Add(pos);
        }
        content.Children.Add(heading);
    }

    private static TextBlock PartOfSpeech(string text, double size) =>
        Text(text, size - 1, secondary: true, margin: new Thickness(0, 4, 0, 2));

    private static TextBlock Text(string text, double size, bool secondary = false, bool italic = false, Thickness margin = default)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = size,
            TextWrapping = TextWrapping.Wrap,
            Margin = margin,
            FontStyle = italic ? FontStyles.Italic : FontStyles.Normal,
        };
        block.SetResourceReference(TextBlock.ForegroundProperty,
            secondary ? "TextFillColorSecondaryBrush" : "TextFillColorPrimaryBrush");
        return block;
    }

    /// <summary>
    /// Translates again, bypassing the cache: with the other translator (the switch in the header)
    /// or in the languages picked in the header.
    /// </summary>
    private async Task RetranslateAsync()
    {
        _pending?.Cancel();
        var cts = _pending = new CancellationTokenSource();

        ShowTranslator();
        ShowStatus(Loc.T("popup.translating"));
        Progress.Visibility = Visibility.Visible;
        SetActionsEnabled(false);

        try
        {
            var outcome = _sourceOverride is null && _targetOverride is null
                ? await _translations.TranslateAsync(_sourceText, _translator, cts.Token, useCache: false)
                : await _translations.TranslateInDirectionAsync(_sourceText, _translator, _sourceOverride, _targetOverride, cts.Token);
            if (cts.IsCancellationRequested) return;
            DisplayOutcome(outcome);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (TranslationException e)
        {
            Log.Error("Translation failed", e);
            DisplayError(e.Message);
        }
        finally
        {
            if (ReferenceEquals(_pending, cts)) Progress.Visibility = Visibility.Collapsed;
        }
    }

    private void SetActionsEnabled(bool enabled)
    {
        CopyButton.IsEnabled = enabled;
        ReplaceButton.IsEnabled = enabled && _sourceWindow != 0;
    }

    private void HidePopup()
    {
        if (!IsVisible) return;
        _pending?.Cancel();
        HideDictionary();
        OutsideInputWatcher.Stop();
        _keepOnTop.Stop();
        SetPinned(false);
        ResultBox.ClearSelection();
        if (_serviceMenu is not null) _serviceMenu.IsOpen = false;
        if (_dictionaryMenu is not null) _dictionaryMenu.IsOpen = false;
        ForgetChosenLanguages();
        Hide();
        Win32.SetWindowPos(_hwnd, 0, -32000, -32000, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
    }

    private void ApplyAppearance()
    {
        ResultBox.FontSize = Math.Clamp(_settings.Current.PopupFontSize, 10, 32);
        if (PopupFonts.Family(_settings.Current.PopupFontFamily) is { } family)
        {
            ResultBox.FontFamily = family;
            System.Windows.Documents.TextElement.SetFontFamily(DictionaryPanel, family);
        }
        else
        {
            ResultBox.ClearValue(FontFamilyProperty);
            DictionaryPanel.ClearValue(System.Windows.Documents.TextElement.FontFamilyProperty);
        }
        // The direction is only a note: as small and faint as the dictionary's source line.
        DirectionText.FontSize = Math.Max(ResultBox.FontSize - 2, 10) - 1;
        SourceLanguageButton.FontSize = TargetLanguageButton.FontSize = DirectionArrow.FontSize = CacheNote.FontSize = DirectionText.FontSize;
        BackgroundLayer.Opacity = AppSettings.ClampOpacity(_settings.Current.BackgroundOpacity) / 100.0;
    }

    // ---- Buttons ----------------------------------------------------------------------------

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_translation is null) return;
        _copy(_translation);
        HidePopup();
    }

    private async void Replace_Click(object sender, RoutedEventArgs e)
    {
        if (_translation is null) return;
        var text = TranslationService.KeepSurroundingWhitespace(_sourceText, _translation);
        var target = _sourceWindow;
        HidePopup();
        await _replace(target, text);
    }

    /// <summary>Opens the translator menu and measures the services' response times.</summary>
    private void Translator_Click(object sender, RoutedEventArgs e)
    {
        if (_sourceText.Length == 0) return;
        var menu = _serviceMenu ??= CreateServiceMenu();
        // The current one in bold: with an icon the Fluent menu shows no check mark.
        foreach (MenuItem item in menu.Items)
            item.FontWeight = ((ServiceEntry<TranslatorKind>)item.Header).Kind == _translator ? FontWeights.SemiBold : FontWeights.Normal;
        menu.IsOpen = true;
        _ = ProbeServicesAsync();
    }

    private ContextMenu CreateServiceMenu() => CreateMenu(TranslatorButton, _services, SelectTranslator);

    private ContextMenu CreateMenu<TKind>(Button button, ServiceEntry<TKind>[] services, Action<TKind> select)
    {
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        foreach (var service in services)
        {
            var item = new MenuItem
            {
                Header = service,
                HeaderTemplate = (DataTemplate)FindResource("ServiceHeader"),
                Icon = new ServiceIcon { Icon = service.Icon, Width = 16, Height = 16 },
            };
            item.Click += (_, _) => select(service.Kind);
            menu.Items.Add(item);
        }
        return menu;
    }

    /// <summary>Every opening measures again; late results of an earlier opening are dropped.</summary>
    private async Task ProbeServicesAsync()
    {
        var round = ++_probeRound;
        foreach (var service in _services) service.Probe = ProbeResult.Waiting;
        await Task.WhenAll(_services.Select(async service =>
        {
            var result = await ServiceProbe.ProbeAsync(_translations.Get(service.Kind));
            if (round == _probeRound) service.Probe = result;
        }));
    }

    /// <summary>The choice is the setting too: the next translation uses it, and the settings show it.</summary>
    private void SelectTranslator(TranslatorKind kind)
    {
        if (kind == _translator) return;
        _translator = kind;
        if (_settings.Current.Translator != kind) _settings.Update(s => s.Translator = kind);
        _ = RetranslateAsync();
    }

    /// <summary>Opens the dictionary menu and measures the dictionaries' response times.</summary>
    private void Dictionary_Click(object sender, RoutedEventArgs e)
    {
        if (_sourceText.Length == 0) return;
        var menu = _dictionaryMenu ??= CreateMenu(DictionaryButton, _dictionaryServices, SelectDictionary);
        foreach (MenuItem item in menu.Items)
            item.FontWeight = ((ServiceEntry<DictionaryKind>)item.Header).Kind == _dictionary ? FontWeights.SemiBold : FontWeights.Normal;
        menu.IsOpen = true;
        _ = ProbeDictionariesAsync();
    }

    private async Task ProbeDictionariesAsync()
    {
        var round = ++_dictionaryProbeRound;
        foreach (var service in _dictionaryServices) service.Probe = ProbeResult.Waiting;
        await Task.WhenAll(_dictionaryServices.Select(async service =>
        {
            var result = await ServiceProbe.ProbeAsync(_dictionaries.Get(service.Kind));
            if (round == _dictionaryProbeRound) service.Probe = result;
        }));
    }

    /// <summary>Like the translator, the choice is saved to the settings as well.</summary>
    private void SelectDictionary(DictionaryKind kind)
    {
        if (kind == _dictionary) return;
        _dictionary = kind;
        if (_settings.Current.Dictionary != kind) _settings.Update(s => s.Dictionary = kind);
        ShowDictionaryService();
        if (_outcome is not null) _ = LookUpWordAsync(_outcome);
    }

    // ---- Languages --------------------------------------------------------------------------

    /// <summary>A status in the header in place of the direction: translating, an error, a message.</summary>
    private void ShowStatus(string text)
    {
        DirectionText.Text = text;
        DirectionText.Visibility = Visibility.Visible;
        DirectionPanel.Visibility = Visibility.Collapsed;
    }

    /// <summary>Back to automatic languages: for a new text, and when the popup closes.</summary>
    private void ForgetChosenLanguages()
    {
        _sourceOverride = null;
        _targetOverride = null;
        if (_languageMenu is not null) _languageMenu.IsOpen = false;
    }

    private void SourceLanguage_Click(object sender, RoutedEventArgs e) =>
        OpenLanguageMenu(SourceLanguageButton, _outcome?.Source, code =>
        {
            _sourceOverride = code;
            _ = RetranslateAsync();
        });

    private void TargetLanguage_Click(object sender, RoutedEventArgs e) =>
        OpenLanguageMenu(TargetLanguageButton, _outcome?.Target, code =>
        {
            _targetOverride = code;
            _ = RetranslateAsync();
        });

    /// <summary>
    /// The languages to pick from: the two from the settings first, a line, then all the others.
    /// The one shown now is in bold; picking it changes nothing.
    /// </summary>
    private void OpenLanguageMenu(Button button, string? current, Action<string> select)
    {
        if (_outcome is null || _sourceText.Length == 0) return;
        if (_languageMenu is not null) _languageMenu.IsOpen = false;
        var menu = _languageMenu = new ContextMenu
        {
            PlacementTarget = button,
            Placement = PlacementMode.Bottom,
            Style = (Style)FindResource("ScrollingMenu"),
        };

        var settings = _settings.Current;
        var favourites = new[] { settings.MainLanguage, settings.AlternateLanguage }
            .Where(c => !string.IsNullOrEmpty(c))
            .DistinctBy(Languages.Base)
            .ToList();
        void Add(string code)
        {
            var item = new MenuItem
            {
                Header = Languages.Name(code),
                FontWeight = Languages.Same(code, current) ? FontWeights.SemiBold : FontWeights.Normal,
            };
            item.Click += (_, _) =>
            {
                if (Languages.Same(code, current)) return;
                Log.Info($"Popup: language chosen by hand, {(ReferenceEquals(button, SourceLanguageButton) ? "from" : "into")} {code}");
                select(code);
            };
            menu.Items.Add(item);
        }

        foreach (var code in favourites) Add(code);
        if (favourites.Count > 0) menu.Items.Add(new Separator());
        foreach (var language in Languages.Selectable)
            if (!favourites.Any(f => Languages.Same(f, language.Code))) Add(language.Code);
        menu.IsOpen = true;
    }

    private void Pin_Click(object sender, RoutedEventArgs e) => SetPinned(!_pinned);

    /// <summary>Opens the settings; an unpinned popup closes, as it would on a click elsewhere.</summary>
    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (!_pinned) HidePopup();
        _openSettings();
    }

    private void SetPinned(bool pinned)
    {
        _pinned = pinned;
        PinFill.Visibility = pinned ? Visibility.Visible : Visibility.Hidden;
        PinButton.ToolTip = Loc.T(pinned ? "popup.unpinTip" : "popup.pinTip");
    }

    /// <summary>The current translator's logo, with a tooltip naming it.</summary>
    private void ShowTranslator()
    {
        TranslatorIcon.Icon = ServiceIcon.For(_translator);
        TranslatorButton.ToolTip = Loc.T("popup.translatorTip", _translator == TranslatorKind.DeepL ? "DeepL" : "Google");
    }

    /// <summary>
    /// The dictionary's logo, when the settings show both its button and the dictionary itself;
    /// with a tooltip naming it.
    /// </summary>
    private void ShowDictionaryService()
    {
        var settings = _settings.Current;
        DictionaryButton.Visibility = settings.ShowDictionaryButton && settings.ShowDictionary && _sourceText.Length > 0
            ? Visibility.Visible : Visibility.Collapsed;
        DictionaryIcon.Icon = ServiceIcon.For(_dictionary);
        DictionaryButton.ToolTip = Loc.T("popup.dictionaryTip", _dictionaryServices.First(d => d.Kind == _dictionary).Name);
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        _userMoved = true;
        DragMove();
    }

    // ---- Placement --------------------------------------------------------------------------

    /// <summary>Places the popup against the selected text if it is known, otherwise next to the cursor.</summary>
    private void Reposition()
    {
        if (_hwnd == 0) return;
        var (x, y) = _textAnchor is { } text ? PlaceAboveText(text) : PlaceNearCursor(_cursorAnchor);
        Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, x, y, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
    }

    /// <summary>The window size in physical pixels on a monitor with the given scale.</summary>
    private (int Width, int Height) PixelSize(double scale) =>
        ((int)Math.Ceiling(Math.Max(ActualWidth, MinWidth) * scale), (int)Math.Ceiling(Math.Max(ActualHeight, 80) * scale));

    /// <summary>
    /// Above the text, so the popup does not cover what it translates; below it when there is no
    /// room above. Aligned to the text's left edge rather than centred: a wide selection would
    /// otherwise put the popup far from where the sentence starts, which is where reading begins.
    /// </summary>
    private (int X, int Y) PlaceAboveText(Win32.RECT text)
    {
        var center = new Win32.POINT { X = (text.Left + text.Right) / 2, Y = (text.Top + text.Bottom) / 2 };
        var work = WorkArea(Win32.MonitorFromPoint(center, Win32.MONITOR_DEFAULTTONEAREST), out var scale);
        var (width, height) = PixelSize(scale);
        var gap = (int)(6 * scale);

        var x = Math.Max(Math.Min(text.Left, work.Right - width), work.Left);
        var above = text.Top - gap - height;
        var below = text.Bottom + gap;
        var y = above >= work.Top ? above
            : below + height <= work.Bottom ? below
            : work.Top; // taller than the room on either side: keep it on screen
        return (x, y);
    }

    /// <summary>Just below the cursor, flipped above or left when it would not fit.</summary>
    private (int X, int Y) PlaceNearCursor(Win32.POINT cursor)
    {
        var work = WorkArea(Win32.MonitorFromPoint(cursor, Win32.MONITOR_DEFAULTTONEAREST), out var scale);
        var (width, height) = PixelSize(scale);
        var gap = (int)(12 * scale);

        var x = cursor.X + gap / 2;
        var y = cursor.Y + gap;
        if (x + width > work.Right) x = work.Right - width;
        if (y + height > work.Bottom) y = cursor.Y - height - gap / 2;
        return (Math.Max(x, work.Left), Math.Max(y, work.Top));
    }

    private static Win32.RECT WorkArea(nint monitor, out double scale)
    {
        var info = new Win32.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Win32.MONITORINFO>() };
        Win32.GetMonitorInfo(monitor, ref info);
        scale = Win32.GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1.0;
        return info.rcWork;
    }
}
