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
/// A translator's logo: in colour, or as a single-colour mask painted in the surrounding text
/// colour (the «Цветные значки переводчиков» setting, shared by every icon through <see cref="Colored"/>).
/// </summary>
internal sealed class ServiceIcon : Decorator
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(TranslatorKind), typeof(ServiceIcon),
        new PropertyMetadata(TranslatorKind.Google, (d, _) => ((ServiceIcon)d).Build()));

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

    public TranslatorKind Kind
    {
        get => (TranslatorKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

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
        var deepL = Kind == TranslatorKind.DeepL;
        if (_colored)
        {
            var image = new Image { Source = Load(deepL ? "deepl_color.png" : "google_color.png"), Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            Child = image;
            return;
        }

        var mask = new Rectangle { OpacityMask = new ImageBrush(Load(deepL ? "deepl.png" : "google.png")) { Stretch = Stretch.Uniform } };
        RenderOptions.SetBitmapScalingMode(mask, BitmapScalingMode.HighQuality);
        // Follows the text colour of whatever the icon sits in (a button, a menu item, a list).
        mask.SetBinding(Shape.FillProperty, new Binding { Path = new PropertyPath(TextElement.ForegroundProperty), Source = this });
        Child = mask;
    }

    private static BitmapImage Load(string name)
    {
        if (Images.TryGetValue(name, out var cached)) return cached;
        var image = new BitmapImage(new Uri($"pack://application:,,,/DTranslate;component/Assets/{name}"));
        image.Freeze();
        return Images[name] = image;
    }
}

/// <summary>A translator in a list or menu: its name, logo and the last measured response time.</summary>
internal sealed class ServiceEntry(TranslatorKind kind, string name) : INotifyPropertyChanged
{
    private ProbeResult _probe = ProbeResult.Waiting;

    public TranslatorKind Kind { get; } = kind;
    public string Name { get; } = name;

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

    public static ServiceEntry[] CreateAll() =>
    [
        new(TranslatorKind.Google, "Google Translate"),
        new(TranslatorKind.DeepL, "DeepL"),
    ];

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
