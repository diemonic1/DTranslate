using System.Windows.Media;

namespace DTranslate.Views;

/// <summary>The loading bar colours offered in the settings.</summary>
internal static class LoadingBarColors
{
    public sealed record Choice(string Value, string Name)
    {
        /// <summary>The swatch in the list: the colour itself, or the accent for the system choice.</summary>
        public Brush? Swatch { get; } = TryParse(Value) is { } color ? new SolidColorBrush(color) : null;
    }

    public static readonly Choice[] All =
    [
        new("", "Акцент Windows"),
        new("#0078D4", "Синий"),
        new("#00B7C3", "Бирюзовый"),
        new("#16C60C", "Зелёный"),
        new("#FFB900", "Жёлтый"),
        new("#F7630C", "Оранжевый"),
        new("#E81123", "Красный"),
        new("#E3008C", "Розовый"),
        new("#8764B8", "Фиолетовый"),
        new("#FFFFFF", "Белый"),
        new("#7A7574", "Серый"),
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
}
