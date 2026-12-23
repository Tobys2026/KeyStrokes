using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace KeyStrokes.Controls;

/// <summary>
/// A card with a soft drop shadow drawn as plain shapes. A DropShadowEffect on the
/// card would re-blur the whole surface every time a counter inside it changes, and
/// would render the card's text without ClearType.
/// </summary>
public sealed class CardBorder : Border
{
    private const int Layers = 12;
    private const double Spread = 17;
    private const double ShadowOffset = 8;

    private static readonly Brush ShadowBrush = CreateShadowBrush();

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w > 0 && h > 0)
        {
            double radius = CornerRadius.TopLeft;
            // The card is slightly see-through, so keep the shadow out from under it.
            var card = new RectangleGeometry(new Rect(0, 0, w, h), radius, radius);

            for (int i = 0; i < Layers; i++)
            {
                double grow = -Spread / 2 + Spread * 1.5 * i / (Layers - 1);
                var rect = new Rect(-grow, ShadowOffset - grow, Math.Max(0, w + grow * 2), Math.Max(0, h + grow * 2));
                var layer = new RectangleGeometry(rect, Math.Max(0, radius + grow), Math.Max(0, radius + grow));
                dc.DrawGeometry(ShadowBrush, null,
                    new CombinedGeometry(GeometryCombineMode.Exclude, layer, card));
            }
        }

        base.OnRender(dc);
    }

    private static Brush CreateShadowBrush()
    {
        var brush = new SolidColorBrush(Color.FromArgb(11, 0, 0, 0));
        brush.Freeze();
        return brush;
    }
}
