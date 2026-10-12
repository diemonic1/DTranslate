using System.Globalization;
using System.Windows.Media;

namespace DTranslate.Views;

/// <summary>The loading bar colours offered in the settings, and any colour the user picks.</summary>
internal static class LoadingBarColors
{
    /// <param name="NameKey">Interface string with the colour's name.</param>
    public sealed record Choice(string Value, string NameKey)
    {
        public string Name => Localization.Loc.T(NameKey);

        /// <summary>The swatch: the colour itself, or null for the system accent.</summary>
        public Brush? Swatch { get; } = TryParse(Value) is { } color ? new SolidColorBrush(color) : null;
    }

    public static readonly Choice[] All =
    [
        new("", "color.accent"),
        new("#0078D4", "color.blue"),
        new("#00B7C3", "color.teal"),
        new("#16C60C", "color.green"),
        new("#FFB900", "color.yellow"),
        new("#F7630C", "color.orange"),
        new("#E81123", "color.red"),
        new("#E3008C", "color.pink"),
        new("#8764B8", "color.purple"),
        new("#FFFFFF", "color.white"),
        new("#7A7574", "color.gray"),
    ];

    public static Color? TryParse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try
        {
            return (Color)ColorConverter.ConvertFromString(value);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>A colour typed by the user: <c>#RRGGBB</c>, <c>RRGGBB</c>, <c>#RGB</c> or <c>RGB</c>.</summary>
    public static Color? ParseHex(string? text)
    {
        var hex = (text ?? "").Trim().TrimStart('#');
        if (hex.Length == 3) hex = string.Concat(hex.Select(c => $"{c}{c}"));
        if (hex.Length != 6 || !int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb)) return null;
        return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }

    public static string Format(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    /// <summary>The name of a ready colour, or the code of the user's own one.</summary>
    public static string Name(string? value)
    {
        var choice = All.FirstOrDefault(c => string.Equals(c.Value, value ?? "", StringComparison.OrdinalIgnoreCase));
        if (choice is not null) return choice.Name;
        return TryParse(value) is { } color ? Format(color) : All[0].Name;
    }
}

/// <summary>Hue (0–360), saturation and value (0–1), the coordinates of the colour picker.</summary>
internal static class ColorMath
{
    public static Color FromHsv(double hue, double saturation, double value)
    {
        hue = ((hue % 360) + 360) % 360;
        var c = value * saturation;
        var x = c * (1 - Math.Abs(hue / 60 % 2 - 1));
        var m = value - c;
        var (r, g, b) = (int)(hue / 60) switch
        {
            0 => (c, x, 0d),
            1 => (x, c, 0d),
            2 => (0d, c, x),
            3 => (0d, x, c),
            4 => (x, 0d, c),
            _ => (c, 0d, x),
        };
        return Color.FromRgb(Byte(r + m), Byte(g + m), Byte(b + m));
    }

    public static (double Hue, double Saturation, double Value) ToHsv(Color color)
    {
        double r = color.R / 255d, g = color.G / 255d, b = color.B / 255d;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;
        double hue = 0;
        if (delta > 0)
        {
            if (max == r) hue = 60 * (((g - b) / delta) % 6);
            else if (max == g) hue = 60 * ((b - r) / delta + 2);
            else hue = 60 * ((r - g) / delta + 4);
        }
        if (hue < 0) hue += 360;
        return (hue, max == 0 ? 0 : delta / max, max);
    }

    private static byte Byte(double channel) => (byte)Math.Round(Math.Clamp(channel, 0, 1) * 255);
}
