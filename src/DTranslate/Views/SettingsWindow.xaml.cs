using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using DTranslate.Dictionaries;
using DTranslate.Input;
using DTranslate.Localization;
using DTranslate.Native;
using DTranslate.Settings;
using DTranslate.Translation;
using DTranslate.Updates;
using DTranslate.Util;

namespace DTranslate.Views;

/// <summary>Settings. Every change is applied and saved immediately.</summary>
public partial class SettingsWindow : Window
{
    private static readonly double[] FontSizes = Enumerable.Range(10, 15).Select(size => (double)size).ToArray();

    private readonly SettingsStore _settings;
    private readonly HotkeyService _hotkeys;
    private readonly Action _exitApp;
    private readonly Dictionary<TextBox, (HotkeyAction Action, TextBlock Error)> _hotkeyBoxes;
    // True until the saved settings are shown: the controls report changes while the XAML loads.
    private bool _loading = true;

    private readonly ServiceEntry<TranslatorKind>[] _services = ServiceEntries.Translators();
    private readonly ServiceEntry<DictionaryKind>[] _dictionaryServices = ServiceEntries.Dictionaries();
    private readonly TranslationService _translations;
    private readonly DictionaryService _dictionaries;
    private readonly UpdateService _updates;
    private int _probeRound;
    private int _dictionaryProbeRound;

    /// <summary>An interface language in the list: a code, or empty for the system's.</summary>
    private sealed record UiLanguage(string Value, string Name);

    /// <param name="firstRun">The settings opened by themselves on the first launch: say why, and that the program lives in the tray.</param>
    internal SettingsWindow(SettingsStore settings, HotkeyService hotkeys, TranslationService translations,
        DictionaryService dictionaries, UpdateService updates, Action exitApp, bool firstRun = false)
    {
        _settings = settings;
        _translations = translations;
        _dictionaries = dictionaries;
        _updates = updates;
        _hotkeys = hotkeys;
        _exitApp = exitApp;
        InitializeComponent();
        // Never larger than the screen's work area (small laptop displays); the content scrolls instead.
        var area = SystemParameters.WorkArea;
        MaxWidth = Math.Max(400, area.Width - 16);
        MaxHeight = Math.Max(300, area.Height - 16);
        if (Width > MaxWidth) Width = MaxWidth;

        _hotkeyBoxes = new()
        {
            [ShowHotkeyBox] = (HotkeyAction.ShowTranslation, ShowHotkeyError),
            [ReplaceHotkeyBox] = (HotkeyAction.Replace, ReplaceHotkeyError),
            [LayoutHotkeyBox] = (HotkeyAction.FixLayout, LayoutHotkeyError),
        };
        foreach (var box in _hotkeyBoxes.Keys)
        {
            box.GotKeyboardFocus += HotkeyBox_GotFocus;
            box.LostKeyboardFocus += HotkeyBox_LostFocus;
            box.PreviewKeyDown += HotkeyBox_PreviewKeyDown;
        }

        FirstRunBanner.Visibility = firstRun ? Visibility.Visible : Visibility.Collapsed;
        TranslatorCombo.ItemsSource = _services;
        DictionaryCombo.ItemsSource = _dictionaryServices;
        FontSizeCombo.ItemsSource = FontSizes;
        FontList.ItemsSource = PopupFonts.All;
        CollectionViewSource.GetDefaultView(PopupFonts.All).Filter = font =>
            PopupFonts.Matches((PopupFonts.Choice)font, FontSearchBox.Text);

        Load();
        Loc.Changed += OnLanguageChanged;
        SourceInitialized += (_, _) =>
        {
            ApplyBackground();
            WindowBackdrop.OnThemeChanged(this, ApplyBackground);
        };
        // Nothing is focused at first, so no hotkey box starts recording by itself.
        Loaded += (_, _) =>
        {
            Keyboard.ClearFocus();
            _ = ProbeServicesAsync();
            _ = ProbeDictionariesAsync();
        };
        // Never leave the shortcuts suspended once the user is no longer recording one.
        Deactivated += (_, _) => Keyboard.ClearFocus();
        Closed += (_, _) =>
        {
            _hotkeys.Resume();
            _settings.Changed -= OnSettingsChanged;
            Loc.Changed -= OnLanguageChanged;
        };
        _settings.Changed += OnSettingsChanged;
    }

    private void Load()
    {
        _loading = true;
        var s = _settings.Current;
        ShowHotkeyBox.Text = Display(s.ShowTranslationHotkey);
        ReplaceHotkeyBox.Text = Display(s.ReplaceHotkey);
        LayoutHotkeyBox.Text = Display(s.FixLayoutHotkey);

        TranslatorCombo.SelectedIndex = s.Translator == TranslatorKind.DeepL ? 1 : 0;
        ShowLanguageLists();
        DeepLKeyBox.Password = s.DeepLApiKey;
        ShowDictionaryCheck.IsChecked = s.ShowDictionary;
        DictionaryOptions.Opacity = s.ShowDictionary ? 1 : 0.4;
        DictionaryCombo.SelectedItem = _dictionaryServices.FirstOrDefault(d => d.Kind == s.Dictionary) ?? _dictionaryServices[0];

        ThemeCombo.SelectedIndex = (int)s.Theme;
        FontSizeCombo.SelectedItem = FontSizes.OrderBy(f => Math.Abs(f - s.PopupFontSize)).First();
        ShowFontFamily(s.PopupFontFamily);
        PlacementCombo.SelectedIndex = (int)s.PopupPlacement;
        HideTrayCheck.IsChecked = s.HideTrayIcon;
        CopyOnReplaceCheck.IsChecked = s.CopyOnReplace;
        WriteLogCheck.IsChecked = s.WriteLogNextToExe;
        AutoUpdateCheck.IsChecked = s.AutoUpdate;
        ColoredIconsCheck.IsChecked = s.ColoredServiceIcons;
        DictionaryButtonCheck.IsChecked = s.ShowDictionaryButton;
        ShowBarColor(s.LoadingBarColor);
        OpacitySlider.Value = AppSettings.ClampOpacity(s.BackgroundOpacity);
        OpacityText.Text = $"{(int)OpacitySlider.Value} %";
        _loading = false;

        RefreshHotkeyErrors();
    }

    /// <summary>
    /// The lists whose items are named in the interface language, filled again for it: the
    /// interface languages, the translation languages. Also the texts set from code.
    /// </summary>
    private void ShowLanguageLists()
    {
        var wasLoading = _loading;
        _loading = true;
        var s = _settings.Current;

        Title = Loc.T("settings.title", AppVersion.Current);
        VersionText.Text = Loc.T("settings.version", AppVersion.Current);
        FlowDirection = Loc.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        UiLanguage[] uiLanguages =
        [
            new("", Loc.T("settings.uiLanguageSystem", Loc.NativeName(Loc.SystemLanguage()))),
            .. Loc.Supported.Select(l => new UiLanguage(l.Code, l.NativeName)),
        ];
        UiLanguageCombo.ItemsSource = uiLanguages;
        UiLanguageCombo.SelectedItem = uiLanguages.FirstOrDefault(l => l.Value == (Loc.IsSupported(s.InterfaceLanguage) ? s.InterfaceLanguage : ""));

        var languages = Languages.Selectable;
        MainLanguageCombo.ItemsSource = languages;
        AlternateLanguageCombo.ItemsSource = languages;
        MainLanguageCombo.SelectedItem = languages.FirstOrDefault(l => l.Code == Languages.Base(s.MainLanguage));
        AlternateLanguageCombo.SelectedItem = languages.FirstOrDefault(l => l.Code == Languages.Base(s.AlternateLanguage));
        _loading = wasLoading;
    }

    /// <summary>The XAML follows the interface language by itself; the texts set from code are set again.</summary>
    private void OnLanguageChanged()
    {
        ShowLanguageLists();
        UpdateStatus.Text = "";
        foreach (var service in _services) service.Relocalize();
        foreach (var service in _dictionaryServices) service.Relocalize();
        foreach (var (box, (action, _)) in _hotkeyBoxes)
            if (!box.IsKeyboardFocused) box.Text = Display(Get(action));
        ShowBarColor(_settings.Current.LoadingBarColor);
        ShowFontFamily(_settings.Current.PopupFontFamily);
        FontList.Items.Refresh();
        RefreshHotkeyErrors();
    }

    private void UiLanguage_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || UiLanguageCombo.SelectedItem is not UiLanguage language) return;
        // Applied by the app when the setting changes (see App.OnSettingsChanged).
        _settings.Update(s => s.InterfaceLanguage = language.Value);
    }

    private void CopyOnReplace_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Update(s => s.CopyOnReplace = CopyOnReplaceCheck.IsChecked == true);
    }

    private void WriteLog_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        // Turned on or off by the app when the setting changes (see App.OnSettingsChanged).
        _settings.Update(s => s.WriteLogNextToExe = WriteLogCheck.IsChecked == true);
    }

    private void AutoUpdate_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Update(s => s.AutoUpdate = AutoUpdateCheck.IsChecked == true);
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdatesButton.IsEnabled = false;
        UpdateStatus.Text = Loc.T("update.checking");
        UpdateStatus.Text = await _updates.CheckNowAsync() ?? "";
        CheckUpdatesButton.IsEnabled = true;
    }

    private void OnSettingsChanged(AppSettings settings)
    {
        // The translator and the dictionary can also be switched in the popup.
        Dispatcher.BeginInvoke(() => ShowServices(settings));
        // Registration results are known only after the app re-applies the shortcuts,
        // and a theme change puts the Fluent backdrop back.
        Dispatcher.BeginInvoke(RefreshHotkeyErrors);
        Dispatcher.BeginInvoke(ApplyBackground);
    }

    /// <summary>
    /// The window's own solid background at the chosen opacity (fully opaque at 100 %); the title
    /// bar stays opaque. Always this way rather than switching back to the theme's Mica at 100 %:
    /// switching back left a black window.
    /// </summary>
    private void ApplyBackground()
    {
        Background = Brushes.Transparent;
        BackgroundLayer.Opacity = AppSettings.ClampOpacity(_settings.Current.BackgroundOpacity) / 100.0;
        WindowBackdrop.Apply(this, frameOverClient: false);
        // The title bar in the window's background colour, but always opaque.
        if (BackgroundLayer.Background is SolidColorBrush background && TryFindResource("TextFillColorPrimaryBrush") is SolidColorBrush text)
            WindowBackdrop.SetTitleBarColors(this, background.Color, text.Color);
    }

    private void ShowServices(AppSettings s)
    {
        var wasLoading = _loading;
        _loading = true;
        TranslatorCombo.SelectedIndex = s.Translator == TranslatorKind.DeepL ? 1 : 0;
        DictionaryCombo.SelectedItem = _dictionaryServices.FirstOrDefault(d => d.Kind == s.Dictionary) ?? _dictionaryServices[0];
        _loading = wasLoading;
    }

    private static string Display(string gesture) =>
        HotkeyGesture.Parse(gesture) is { IsEmpty: false } parsed ? parsed.ToString() : Loc.T("settings.hotkey.none");

    // ---- Hotkey recording -------------------------------------------------------------------

    private void HotkeyBox_GotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Our own shortcuts would swallow the keys being recorded.
        _hotkeys.Suspend();
        ((TextBox)sender).Text = Loc.T("settings.hotkey.press");
    }

    private void HotkeyBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        var box = (TextBox)sender;
        box.Text = Display(Get(_hotkeyBoxes[box].Action));
        // Another hotkey box may be taking focus; it suspends again right away.
        _hotkeys.Resume();
        RefreshHotkeyErrors();
    }

    private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var box = (TextBox)sender;
        var (action, error) = _hotkeyBoxes[box];
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        if (IsWinDown()) modifiers |= ModifierKeys.Windows;

        switch (key)
        {
            case Key.Escape when modifiers == ModifierKeys.None:
                Keyboard.ClearFocus();
                return;
            case Key.Delete or Key.Back when modifiers == ModifierKeys.None:
                Set(action, "");
                Keyboard.ClearFocus();
                return;
            case Key.Tab when modifiers == ModifierKeys.None:
                Keyboard.ClearFocus();
                return;
        }

        if (HotkeyGesture.IsModifierKey(key))
        {
            box.Text = modifiers != ModifierKeys.None ? PartialText(modifiers) : Loc.T("settings.hotkey.press");
            return;
        }

        var gesture = new HotkeyGesture(modifiers, key);
        if (!gesture.IsValid)
        {
            ShowError(error, Loc.T("settings.hotkey.needModifier"));
            return;
        }

        var duplicate = _hotkeyBoxes.Values.FirstOrDefault(v =>
            v.Action != action && HotkeyGesture.Parse(Get(v.Action)) == gesture);
        if (duplicate.Error is not null)
        {
            ShowError(error, Loc.T("settings.hotkey.duplicate"));
            return;
        }

        Set(action, gesture.ToString());
        Keyboard.ClearFocus();
    }

    private static string PartialText(ModifierKeys modifiers)
    {
        var parts = new List<string>();
        if ((modifiers & ModifierKeys.Control) != 0) parts.Add("Ctrl");
        if ((modifiers & ModifierKeys.Alt) != 0) parts.Add("Alt");
        if ((modifiers & ModifierKeys.Shift) != 0) parts.Add("Shift");
        if ((modifiers & ModifierKeys.Windows) != 0) parts.Add("Win");
        return string.Join("+", parts) + "+…";
    }

    private static bool IsWinDown() => Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin);

    private string Get(HotkeyAction action) => action switch
    {
        HotkeyAction.ShowTranslation => _settings.Current.ShowTranslationHotkey,
        HotkeyAction.Replace => _settings.Current.ReplaceHotkey,
        _ => _settings.Current.FixLayoutHotkey,
    };

    private void Set(HotkeyAction action, string value) => _settings.Update(s =>
    {
        switch (action)
        {
            case HotkeyAction.ShowTranslation: s.ShowTranslationHotkey = value; break;
            case HotkeyAction.Replace: s.ReplaceHotkey = value; break;
            default: s.FixLayoutHotkey = value; break;
        }
    });

    private void RefreshHotkeyErrors()
    {
        if (_hotkeys.IsSuspended) return;
        foreach (var (_, (action, error)) in _hotkeyBoxes)
        {
            var gesture = HotkeyGesture.Parse(Get(action));
            if (gesture.IsValid && !_hotkeys.IsRegistered(action))
                ShowError(error, Loc.T("settings.hotkey.taken"));
            else
                error.Visibility = Visibility.Collapsed;
        }
    }

    private static void ShowError(TextBlock error, string message)
    {
        error.Text = message;
        error.Visibility = Visibility.Visible;
    }

    // ---- Other settings ---------------------------------------------------------------------

    private void Translation_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _settings.Update(s =>
        {
            s.Translator = TranslatorCombo.SelectedIndex == 1 ? TranslatorKind.DeepL : TranslatorKind.Google;
            if (MainLanguageCombo.SelectedItem is Languages.Language main) s.MainLanguage = main.Code;
            if (AlternateLanguageCombo.SelectedItem is Languages.Language alternate) s.AlternateLanguage = alternate.Code;
        });
    }

    private void Dictionary_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        // Off: the choice below stays changeable, only faded, so it is clear it does nothing now.
        DictionaryOptions.Opacity = ShowDictionaryCheck.IsChecked == true ? 1 : 0.4;
        _settings.Update(s =>
        {
            s.ShowDictionary = ShowDictionaryCheck.IsChecked == true;
            if (DictionaryCombo.SelectedItem is ServiceEntry<DictionaryKind> dictionary) s.Dictionary = dictionary.Kind;
        });
    }

    private void DeepLKey_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Update(s => s.DeepLApiKey = DeepLKeyBox.Password.Trim());
    }

    // ---- Font search --------------------------------------------------------------------------

    private void FontFamily_Click(object sender, RoutedEventArgs e)
    {
        FontSearchBox.Text = "";
        var current = PopupFonts.Find(_settings.Current.PopupFontFamily);
        FontList.SelectedItem = current;
        FontFamilyPopup.IsOpen = true;
        // After the popup has its layout: then the list can scroll and the box take the focus.
        Dispatcher.BeginInvoke(() =>
        {
            FontList.ScrollIntoView(current);
            FontSearchBox.Focus();
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void FontSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        FontSearchHint.Visibility = FontSearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        CollectionViewSource.GetDefaultView(PopupFonts.All).Refresh();
        // The best match first: the default is always listed, so skip it once something is typed.
        var first = FontList.Items.Cast<PopupFonts.Choice>()
            .FirstOrDefault(c => FontSearchBox.Text.Trim().Length == 0 || c.Value.Length > 0);
        FontList.SelectedItem = first;
        if (first is not null) FontList.ScrollIntoView(first);
    }

    /// <summary>Enter picks the highlighted font, the arrows move through the list, Esc closes.</summary>
    private void FontSearch_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                PickFont(FontList.SelectedItem as PopupFonts.Choice);
                e.Handled = true;
                break;
            case Key.Down or Key.Up when FontList.Items.Count > 0:
                var index = Math.Clamp(FontList.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, FontList.Items.Count - 1);
                FontList.SelectedIndex = index;
                FontList.ScrollIntoView(FontList.SelectedItem);
                e.Handled = true;
                break;
            case Key.Escape:
                FontFamilyPopup.IsOpen = false;
                e.Handled = true;
                break;
        }
    }

    private void FontList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        PickFont(FontList.SelectedItem as PopupFonts.Choice);
        e.Handled = true;
    }

    private void FontList_MouseUp(object sender, MouseButtonEventArgs e)
    {
        // Only a click on a font, not on the scroll bar.
        if (ItemsControl.ContainerFromElement(FontList, (DependencyObject)e.OriginalSource) is ListBoxItem { Content: PopupFonts.Choice font })
            PickFont(font);
    }

    private void PickFont(PopupFonts.Choice? font)
    {
        if (font is null) return;
        FontFamilyPopup.IsOpen = false;
        ShowFontFamily(font.Value);
        if (font.Value != _settings.Current.PopupFontFamily) _settings.Update(s => s.PopupFontFamily = font.Value);
    }

    /// <summary>The button names the font and is written in it.</summary>
    private void ShowFontFamily(string value)
    {
        var font = PopupFonts.Find(value);
        FontFamilyName.Text = font.Name;
        FontFamilyName.FontFamily = font.Family ?? PopupFonts.ThemeFamily;
    }

    private void Appearance_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _settings.Update(s =>
        {
            s.Theme = (ThemeKind)Math.Max(0, ThemeCombo.SelectedIndex);
            if (FontSizeCombo.SelectedItem is double size) s.PopupFontSize = size;
            s.PopupPlacement = (PopupPlacement)Math.Max(0, PlacementCombo.SelectedIndex);
        });
    }

    private void Opacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OpacityText is null) return; // while the XAML is still loading
        var percent = (int)Math.Round(OpacitySlider.Value);
        OpacityText.Text = $"{percent} %";
        if (_loading || percent == _settings.Current.BackgroundOpacity) return;
        _settings.Update(s => s.BackgroundOpacity = percent);
    }

    private void BarColor_Click(object sender, RoutedEventArgs e)
    {
        BarColorPicker.Select(_settings.Current.LoadingBarColor);
        BarColorPopup.IsOpen = true;
    }

    private void BarColor_Picked(string value)
    {
        ShowBarColor(value);
        if (value != _settings.Current.LoadingBarColor) _settings.Update(s => s.LoadingBarColor = value);
    }

    /// <summary>The button shows the colour and its name, or its code for the user's own one.</summary>
    private void ShowBarColor(string value)
    {
        if (LoadingBarColors.TryParse(value) is { } color) BarColorSwatch.Background = new SolidColorBrush(color);
        else BarColorSwatch.SetResourceReference(Border.BackgroundProperty, "AccentFillColorDefaultBrush");
        BarColorName.Text = LoadingBarColors.Name(value);
    }

    private void ColoredIcons_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Update(s => s.ColoredServiceIcons = ColoredIconsCheck.IsChecked == true);
    }

    private void DictionaryButton_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Update(s => s.ShowDictionaryButton = DictionaryButtonCheck.IsChecked == true);
    }

    // ---- Response times ---------------------------------------------------------------------

    private void Probe_Click(object sender, RoutedEventArgs e) => _ = ProbeServicesAsync();

    /// <summary>Measures every translator again; results of an earlier round that arrive late are dropped.</summary>
    private async Task ProbeServicesAsync()
    {
        var round = ++_probeRound;
        ProbeButton.IsEnabled = false;
        foreach (var service in _services) service.Probe = ProbeResult.Waiting;
        await Task.WhenAll(_services.Select(async service =>
        {
            var result = await ServiceProbe.ProbeAsync(_translations.Get(service.Kind));
            if (round == _probeRound) service.Probe = result;
        }));
        if (round == _probeRound) ProbeButton.IsEnabled = true;
    }

    private void DictionaryProbe_Click(object sender, RoutedEventArgs e) => _ = ProbeDictionariesAsync();

    /// <summary>Measures every dictionary again; any answer that is not an error counts.</summary>
    private async Task ProbeDictionariesAsync()
    {
        var round = ++_dictionaryProbeRound;
        DictionaryProbeButton.IsEnabled = false;
        foreach (var service in _dictionaryServices) service.Probe = ProbeResult.Waiting;
        await Task.WhenAll(_dictionaryServices.Select(async service =>
        {
            var result = await ServiceProbe.ProbeAsync(_dictionaries.Get(service.Kind));
            if (round == _dictionaryProbeRound) service.Probe = result;
        }));
        if (round == _dictionaryProbeRound) DictionaryProbeButton.IsEnabled = true;
    }

    private void HideTray_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Update(s => s.HideTrayIcon = HideTrayCheck.IsChecked == true);
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => _exitApp();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
