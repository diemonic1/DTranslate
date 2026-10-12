using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace DTranslate.Views;

/// <summary>
/// A small colour picker: saturation/brightness square, hue strip, the ready colours and a code
/// field. The value is <c>#RRGGBB</c>, or empty for the Windows accent colour.
/// </summary>
public partial class ColorPicker : UserControl
{
    private double _hue, _saturation = 1, _value = 1;
    private string _picked = "";
    // While the code field is filled in from code, its edits are not the user's.
    private bool _updatingHex;

    /// <summary>
    /// A colour was chosen: a click on a ready one, the end of a drag, or a valid code typed.
    /// Not raised while dragging, so the settings are not saved on every mouse move.
    /// </summary>
    public event Action<string>? Picked;

    public ColorPicker()
    {
        InitializeComponent();
        foreach (var choice in LoadingBarColors.All) Swatches.Children.Add(CreateSwatch(choice));
        SizeChanged += (_, _) => PlaceMarkers();
    }

    /// <summary>Shows <paramref name="value"/> without raising <see cref="Picked"/>.</summary>
    public void Select(string value)
    {
        _picked = value;
        var color = LoadingBarColors.TryParse(value) ?? AccentColor();
        (_hue, _saturation, _value) = ColorMath.ToHsv(color);
        Refresh(updateHex: true);
    }

    private Button CreateSwatch(LoadingBarColors.Choice choice)
    {
        var dot = new Ellipse { Width = 18, Height = 18, StrokeThickness = 1 };
        dot.SetResourceReference(Shape.StrokeProperty, "CardStrokeColorDefaultBrush");
        if (choice.Swatch is { } brush) dot.Fill = brush;
        else dot.SetResourceReference(Shape.FillProperty, "AccentFillColorDefaultBrush");

        var button = new Button
        {
            Content = dot,
            Padding = new Thickness(2),
            Margin = new Thickness(0, 0, 3, 3),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            MinWidth = 0,
            MinHeight = 0,
        };
        button.SetBinding(ToolTipProperty, new System.Windows.Data.Binding($"[{choice.NameKey}]") { Source = Localization.Loc.Instance });
        button.Click += (_, _) =>
        {
            Select(choice.Value);
            Picked?.Invoke(choice.Value);
        };
        return button;
    }

    private Color AccentColor() =>
        TryFindResource("AccentFillColorDefaultBrush") is SolidColorBrush accent ? accent.Color : Color.FromRgb(0x00, 0x78, 0xD4);

    private Color Current => ColorMath.FromHsv(_hue, _saturation, _value);

    private void Refresh(bool updateHex)
    {
        HueLayer.Background = new SolidColorBrush(ColorMath.FromHsv(_hue, 1, 1));
        Preview.Background = new SolidColorBrush(Current);
        if (updateHex)
        {
            _updatingHex = true;
            HexBox.Text = _picked.Length == 0 ? "" : LoadingBarColors.Format(Current);
            HexBox.ClearValue(Control.BorderBrushProperty);
            _updatingHex = false;
        }
        PlaceMarkers();
    }

    private void PlaceMarkers()
    {
        Canvas.SetLeft(SvMarker, _saturation * SvArea.ActualWidth - SvMarker.Width / 2);
        Canvas.SetTop(SvMarker, (1 - _value) * SvArea.ActualHeight - SvMarker.Height / 2);
        Canvas.SetLeft(HueMarker, _hue / 360 * (HueArea.ActualWidth - HueMarker.Width));
    }

    // ---- Dragging ---------------------------------------------------------------------------

    private void SvArea_MouseDown(object sender, MouseButtonEventArgs e)
    {
        SvArea.CaptureMouse();
        PickSaturationValue(e.GetPosition(SvArea));
    }

    private void SvArea_MouseMove(object sender, MouseEventArgs e)
    {
        if (SvArea.IsMouseCaptured) PickSaturationValue(e.GetPosition(SvArea));
    }

    private void HueArea_MouseDown(object sender, MouseButtonEventArgs e)
    {
        HueArea.CaptureMouse();
        PickHue(e.GetPosition(HueArea));
    }

    private void HueArea_MouseMove(object sender, MouseEventArgs e)
    {
        if (HueArea.IsMouseCaptured) PickHue(e.GetPosition(HueArea));
    }

    private void Area_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not IInputElement area || !area.IsMouseCaptured) return;
        area.ReleaseMouseCapture();
        Picked?.Invoke(_picked);
    }

    private void PickSaturationValue(Point point)
    {
        _saturation = Math.Clamp(point.X / Math.Max(SvArea.ActualWidth, 1), 0, 1);
        _value = 1 - Math.Clamp(point.Y / Math.Max(SvArea.ActualHeight, 1), 0, 1);
        _picked = LoadingBarColors.Format(Current);
        Refresh(updateHex: true);
    }

    private void PickHue(Point point)
    {
        _hue = Math.Clamp(point.X / Math.Max(HueArea.ActualWidth, 1), 0, 1) * 359.9;
        // A grey or black has no hue to show: give the drag something visible.
        if (_saturation < 0.05) _saturation = 1;
        if (_value < 0.05) _value = 1;
        _picked = LoadingBarColors.Format(Current);
        Refresh(updateHex: true);
    }

    // ---- Typing -----------------------------------------------------------------------------

    private void HexBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingHex) return;
        if (LoadingBarColors.ParseHex(HexBox.Text) is not { } color)
        {
            // Half-typed codes are normal; mark only what can no longer become one.
            if (HexBox.Text.Trim().TrimStart('#').Length >= 6)
                HexBox.SetResourceReference(Control.BorderBrushProperty, "SystemFillColorCriticalBrush");
            return;
        }
        HexBox.ClearValue(Control.BorderBrushProperty);
        (_hue, _saturation, _value) = ColorMath.ToHsv(color);
        _picked = LoadingBarColors.Format(color);
        Refresh(updateHex: false);
        Picked?.Invoke(_picked);
    }
}
