using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DTranslate.Input;
using DTranslate.Native;
using DTranslate.Settings;
using DTranslate.Translation;
using DTranslate.Util;

namespace DTranslate.Views;

/// <summary>Settings. Every change is applied and saved immediately.</summary>
public partial class SettingsWindow : Window
{
    private static readonly double[] FontSizes = [12, 13, 14, 15, 16, 18, 20, 24];

    private readonly SettingsStore _settings;
    private readonly HotkeyService _hotkeys;
    private readonly Action _exitApp;
    private readonly Dictionary<TextBox, (HotkeyAction Action, TextBlock Error)> _hotkeyBoxes;
    // True until the saved settings are shown: the controls report changes while the XAML loads.
    private bool _loading = true;

    private readonly ServiceEntry[] _services = ServiceEntry.CreateAll();
    private readonly TranslationService _translations;
    private int _probeRound;

    internal SettingsWindow(SettingsStore settings, HotkeyService hotkeys, TranslationService translations, Action exitApp)
    {
        _settings = settings;
        _translations = translations;
        _hotkeys = hotkeys;
        _exitApp = exitApp;
        InitializeComponent();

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

        VersionText.Text = $"Версия {AppVersion.Current}";
        TranslatorCombo.ItemsSource = _services;
        BarColorCombo.ItemsSource = LoadingBarColors.All;
        MainLanguageCombo.ItemsSource = Languages.Selectable;
        AlternateLanguageCombo.ItemsSource = Languages.Selectable;
        FontSizeCombo.ItemsSource = FontSizes;

        Load();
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
        };
        // Never leave the shortcuts suspended once the user is no longer recording one.
        Deactivated += (_, _) => Keyboard.ClearFocus();
        Closed += (_, _) =>
        {
            _hotkeys.Resume();
            _settings.Changed -= OnSettingsChanged;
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
        MainLanguageCombo.SelectedItem = Languages.Selectable.FirstOrDefault(l => l.Code == Languages.Base(s.MainLanguage));
        AlternateLanguageCombo.SelectedItem = Languages.Selectable.FirstOrDefault(l => l.Code == Languages.Base(s.AlternateLanguage));
        DeepLKeyBox.Password = s.DeepLApiKey;

        ThemeCombo.SelectedIndex = (int)s.Theme;
        FontSizeCombo.SelectedItem = FontSizes.OrderBy(f => Math.Abs(f - s.PopupFontSize)).First();
        PlacementCombo.SelectedIndex = (int)s.PopupPlacement;
        HideTrayCheck.IsChecked = s.HideTrayIcon;
        ColoredIconsCheck.IsChecked = s.ColoredServiceIcons;
        BarColorCombo.SelectedItem = LoadingBarColors.All.FirstOrDefault(c =>
            string.Equals(c.Value, s.LoadingBarColor, StringComparison.OrdinalIgnoreCase)) ?? LoadingBarColors.All[0];
        OpacitySlider.Value = AppSettings.ClampOpacity(s.BackgroundOpacity);
        OpacityText.Text = $"{(int)OpacitySlider.Value} %";
        _loading = false;

        RefreshHotkeyErrors();
    }

    private void OnSettingsChanged(AppSettings _)
    {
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

    private static string Display(string gesture) =>
        HotkeyGesture.Parse(gesture) is { IsEmpty: false } parsed ? parsed.ToString() : "Нет";

    // ---- Hotkey recording -------------------------------------------------------------------

    private void HotkeyBox_GotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Our own shortcuts would swallow the keys being recorded.
        _hotkeys.Suspend();
        ((TextBox)sender).Text = "Нажмите сочетание…";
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
            box.Text = modifiers != ModifierKeys.None ? PartialText(modifiers) : "Нажмите сочетание…";
            return;
        }

        var gesture = new HotkeyGesture(modifiers, key);
        if (!gesture.IsValid)
        {
            ShowError(error, "Нужен хотя бы один из Ctrl, Alt, Shift или Win.");
            return;
        }

        var duplicate = _hotkeyBoxes.Values.FirstOrDefault(v =>
            v.Action != action && HotkeyGesture.Parse(Get(v.Action)) == gesture);
        if (duplicate.Error is not null)
        {
            ShowError(error, "Это сочетание уже назначено другому действию.");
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
                ShowError(error, "Сочетание занято другой программой — выберите другое.");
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

    private void DeepLKey_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Update(s => s.DeepLApiKey = DeepLKeyBox.Password.Trim());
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

    private void BarColor_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || BarColorCombo.SelectedItem is not LoadingBarColors.Choice choice) return;
        _settings.Update(s => s.LoadingBarColor = choice.Value);
    }

    private void ColoredIcons_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Update(s => s.ColoredServiceIcons = ColoredIconsCheck.IsChecked == true);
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

    private void HideTray_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Update(s => s.HideTrayIcon = HideTrayCheck.IsChecked == true);
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => _exitApp();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
