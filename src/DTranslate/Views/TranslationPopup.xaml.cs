using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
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
    private readonly SettingsStore _settings;
    private readonly Func<nint, string, Task> _replace;
    private readonly Func<string, bool> _copy;
    private readonly Action _openSettings;

    private nint _hwnd;
    private nint _sourceWindow;
    private string _sourceText = "";
    private string? _translation;
    private TranslatorKind _translator;
    private CancellationTokenSource? _pending;
    private bool _userMoved;

    // Where the popup belongs, captured when it is shown: the selected text (physical pixels)
    // or, when that is unknown, the cursor. Placement is recomputed from it whenever the size changes.
    private Win32.RECT? _textAnchor;
    private Win32.POINT _cursorAnchor;
    private bool _warming;
    private bool _pinned;

    // The translator menu, created on first use. Response times are measured only when it opens.
    private readonly ServiceEntry[] _services = ServiceEntry.CreateAll();
    private ContextMenu? _serviceMenu;
    private int _probeRound;

    // Over a fullscreen game the popup is put back on top now and then (see KeepAboveFullScreen).
    private readonly System.Windows.Threading.DispatcherTimer _keepOnTop = new() { Interval = TimeSpan.FromMilliseconds(250) };

    internal TranslationPopup(TranslationService translations, SettingsStore settings,
        Func<nint, string, Task> replace, Func<string, bool> copy, Action openSettings)
    {
        _openSettings = openSettings;
        _translations = translations;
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
        ApplyAppearance();
        _settings.Changed += _ =>
        {
            ApplyAppearance();
            // A theme change puts the Fluent backdrop back; this runs after it.
            Dispatcher.BeginInvoke(() => WindowBackdrop.Apply(this, frameOverClient: true));
        };
    }

    /// <summary>
    /// Shows and hides the window once off-screen at startup, so the rendering pipeline and the
    /// XAML are initialized before the first real use.
    /// </summary>
    public void Prewarm()
    {
        _warming = true;
        Left = -32000;
        Top = -32000;
        DirectionText.Text = "…";
        ShowTranslator();
        Show();
        UpdateLayout();
        Hide();
        _warming = false;
    }

    /// <summary>Shows a finished translation of <paramref name="text"/> copied from <paramref name="sourceWindow"/>.</summary>
    internal void ShowResult(string text, TranslationOutcome outcome, nint sourceWindow, Win32.RECT? textBounds = null)
    {
        _textAnchor = textBounds;
        _pending?.Cancel();
        _sourceText = text;
        _sourceWindow = sourceWindow;
        _translator = outcome.TranslatorName == "DeepL" ? TranslatorKind.DeepL : TranslatorKind.Google;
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
        _sourceText = text;
        _sourceWindow = sourceWindow;
        _translator = translator;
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
        _sourceText = "";
        _translation = null;
        DirectionText.Text = "DTranslate";
        TranslatorButton.Visibility = Visibility.Collapsed;
        Progress.Visibility = Visibility.Collapsed;
        ResultBox.Text = message;
        ActionsPanel.Visibility = Visibility.Collapsed;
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
        if (!IsVisible || _serviceMenu?.IsOpen == true) return false;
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
        ShowTranslator();
        DirectionText.Text = $"{Languages.Name(outcome.Source)} → {Languages.Name(outcome.Target)}" +
                             (outcome.FromCache ? " · из кеша" : "");
        ResultBox.Text = outcome.Text;
        ResultBox.ScrollToHome();
        SetActionsEnabled(true);
    }

    private void DisplayError(string message)
    {
        _translation = null;
        ShowTranslator();
        DirectionText.Text = "Ошибка";
        ResultBox.Text = message;
        SetActionsEnabled(false);
    }

    /// <summary>Translates again with the other translator (the switch in the header), bypassing the cache.</summary>
    private async Task RetranslateAsync()
    {
        _pending?.Cancel();
        var cts = _pending = new CancellationTokenSource();

        ShowTranslator();
        DirectionText.Text = "Перевод…";
        Progress.Visibility = Visibility.Visible;
        SetActionsEnabled(false);

        try
        {
            var outcome = await _translations.TranslateAsync(_sourceText, _translator, cts.Token, useCache: false);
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
        OutsideInputWatcher.Stop();
        _keepOnTop.Stop();
        SetPinned(false);
        ResultBox.ClearSelection();
        if (_serviceMenu is not null) _serviceMenu.IsOpen = false;
        Hide();
        Win32.SetWindowPos(_hwnd, 0, -32000, -32000, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
    }

    private void ApplyAppearance()
    {
        ResultBox.FontSize = Math.Clamp(_settings.Current.PopupFontSize, 10, 32);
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
            item.FontWeight = ((ServiceEntry)item.Header).Kind == _translator ? FontWeights.SemiBold : FontWeights.Normal;
        menu.IsOpen = true;
        _ = ProbeServicesAsync();
    }

    private ContextMenu CreateServiceMenu()
    {
        var menu = new ContextMenu { PlacementTarget = TranslatorButton, Placement = PlacementMode.Bottom };
        foreach (var service in _services)
        {
            var item = new MenuItem
            {
                Header = service,
                HeaderTemplate = (DataTemplate)FindResource("ServiceHeader"),
                Icon = new ServiceIcon { Kind = service.Kind, Width = 16, Height = 16 },
            };
            item.Click += (_, _) => SelectTranslator(service.Kind);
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

    private void SelectTranslator(TranslatorKind kind)
    {
        if (kind == _translator) return;
        _translator = kind;
        _ = RetranslateAsync();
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
        PinButton.ToolTip = pinned ? "Открепить (окно снова будет закрываться при щелчке снаружи)" : "Закрепить поверх всех окон";
    }

    /// <summary>The current translator's logo, with a tooltip naming it.</summary>
    private void ShowTranslator()
    {
        TranslatorIcon.Kind = _translator;
        TranslatorButton.ToolTip = $"Переводчик: {(_translator == TranslatorKind.DeepL ? "DeepL" : "Google")}. Нажмите, чтобы выбрать другой";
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
