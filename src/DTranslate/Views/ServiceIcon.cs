using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using DTranslate.Settings;
using DTranslate.Translation;

namespace DTranslate.Views;

/// <summary>
/// A service's logo: in colour, or as a single-colour mask painted in the surrounding text
/// colour (the «Цветные значки переводчиков» setting, shared by every icon through <see cref="Colored"/>).
/// </summary>
internal sealed class ServiceIcon : Decorator
{
    public const string Google = "google";
    public const string DeepL = "deepl";
    public const string Reverso = "reverso";
    public const string Wiktionary = "wiktionary";

    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(string), typeof(ServiceIcon),
        new PropertyMetadata(Google, (d, _) => ((ServiceIcon)d).Build()));

    /// <summary>Brand colours of the logos drawn as a letter, for the colour mode.</summary>
    private static readonly Brush ReversoBlue = Freeze(new SolidColorBrush(Color.FromRgb(0x0D, 0x6E, 0xBF)));
    private static readonly Brush WiktionaryGray = Freeze(new SolidColorBrush(Color.FromRgb(0x36, 0x36, 0x36)));

    private static readonly Dictionary<string, BitmapImage> Images = new();
    private static bool _colored;

    /// <summary>Raised when <see cref="Colored"/> changes, so every icon on screen redraws.</summary>
    private static event Action? ColoredChanged;

    public ServiceIcon()
    {
        SnapsToDevicePixels = true;
        Loaded += (_, _) =>
        {
            ColoredChanged += Build;
            Build();
        };
        Unloaded += (_, _) => ColoredChanged -= Build;
        Build();
    }

    /// <summary>Which logo: <see cref="Google"/>, <see cref="DeepL"/> or <see cref="Reverso"/>.</summary>
    public string Icon
    {
        get => (string)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public static string For(TranslatorKind kind) => kind == TranslatorKind.DeepL ? DeepL : Google;

    public static string For(DictionaryKind kind) => kind switch
    {
        DictionaryKind.Reverso => Reverso,
        DictionaryKind.Wiktionary => Wiktionary,
        _ => Google,
    };

    public static bool Colored
    {
        get => _colored;
        set
        {
            if (_colored == value) return;
            _colored = value;
            ColoredChanged?.Invoke();
        }
    }

    private void Build()
    {
        if (Icon == Reverso)
        {
            Child = BuildLetter("R", ReversoBlue);
            return;
        }
        if (Icon == Wiktionary)
        {
            Child = BuildLetter("W", WiktionaryGray);
            return;
        }

        var file = Icon == DeepL ? "deepl" : "google";
        if (_colored)
        {
            var image = new Image { Source = Load($"{file}_color.png"), Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            Child = image;
            return;
        }

        var mask = new Rectangle { OpacityMask = new ImageBrush(Load($"{file}.png")) { Stretch = Stretch.Uniform } };
        RenderOptions.SetBitmapScalingMode(mask, BitmapScalingMode.HighQuality);
        // Follows the text colour of whatever the icon sits in (a button, a menu item, a list).
        mask.SetBinding(Shape.FillProperty, new Binding { Path = new PropertyPath(TextElement.ForegroundProperty), Source = this });
        Child = mask;
    }

    /// <summary>
    /// A logo with no picture file: the letter in a rounded square, white on the brand colour or,
    /// single-colour, cut out of a square in the text colour.
    /// </summary>
    private UIElement BuildLetter(string letter, Brush brand)
    {
        var text = new TextBlock
        {
            Text = letter,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var square = new Border { CornerRadius = new CornerRadius(3), Child = new Viewbox { Child = text, Margin = new Thickness(2, 1, 2, 1) } };
        if (_colored)
        {
            square.Background = brand;
            text.Foreground = Brushes.White;
        }
        else
        {
            var foreground = new Binding { Path = new PropertyPath(TextElement.ForegroundProperty), Source = this };
            square.SetBinding(Border.BorderBrushProperty, foreground);
            square.BorderThickness = new Thickness(1.2);
            text.SetBinding(TextBlock.ForegroundProperty, foreground);
        }
        return square;
    }

    private static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    private static BitmapImage Load(string name)
    {
        if (Images.TryGetValue(name, out var cached)) return cached;
        var image = new BitmapImage(new Uri($"pack://application:,,,/DTranslate;component/Assets/{name}"));
        image.Freeze();
        return Images[name] = image;
    }
}

/// <summary>A service in a list or menu: its name, logo and the last measured response time.</summary>
/// <param name="name">The service's own name, or the key of an interface string when it has a translated one.</param>
internal sealed class ServiceEntry<TKind>(TKind kind, string icon, string name) : INotifyPropertyChanged
{
    private ProbeResult _probe = ProbeResult.Waiting;

    public TKind Kind { get; } = kind;
    public string Icon { get; } = icon;
    public string Name => Localization.Loc.T(name);

    public ProbeResult Probe
    {
        get => _probe;
        set
        {
            _probe = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Status));
        }
    }

    public string Status => _probe.Text;

    /// <summary>Shows the name and the response time again in the current interface language.</summary>
    public void Relocalize()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Status));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

internal static class ServiceEntries
{
    public static ServiceEntry<TranslatorKind>[] Translators() =>
    [
        new(TranslatorKind.Google, ServiceIcon.Google, "Google Translate"),
        new(TranslatorKind.DeepL, ServiceIcon.DeepL, "DeepL"),
    ];

    public static ServiceEntry<DictionaryKind>[] Dictionaries() =>
    [
        new(DictionaryKind.Google, ServiceIcon.Google, "service.googleDictionary"),
        new(DictionaryKind.Reverso, ServiceIcon.Reverso, "Reverso Context"),
        new(DictionaryKind.Wiktionary, ServiceIcon.Wiktionary, "Wiktionary"),
    ];
}
