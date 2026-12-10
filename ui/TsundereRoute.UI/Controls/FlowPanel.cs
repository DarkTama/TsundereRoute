using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace TsundereRoute.UI.Controls;

/// <summary>
/// Lays children out left to right and wraps to a new line when the next child no longer fits,
/// like words in a paragraph.
/// </summary>
public sealed class FlowPanel : Panel
{
    public double HorizontalSpacing { get; set; } = 16;

    public double VerticalSpacing { get; set; } = 6;

    protected override Size MeasureOverride(Size availableSize)
    {
        double maxWidth = availableSize.Width;
        double lineWidth = 0, lineHeight = 0, totalHeight = 0, widest = 0;
        bool lineHasItems = false;

        foreach (UIElement child in Children)
        {
            child.Measure(new Size(maxWidth, double.PositiveInfinity));
            Size size = child.DesiredSize;

            double needed = lineHasItems ? lineWidth + HorizontalSpacing + size.Width : size.Width;
            if (lineHasItems && needed > maxWidth)
            {
                widest = Math.Max(widest, lineWidth);
                totalHeight += lineHeight + VerticalSpacing;
                lineWidth = size.Width;
                lineHeight = size.Height;
            }
            else
            {
                lineWidth = needed;
                lineHeight = Math.Max(lineHeight, size.Height);
            }

            lineHasItems = true;
        }

        if (lineHasItems)
        {
            widest = Math.Max(widest, lineWidth);
            totalHeight += lineHeight;
        }

        return new Size(double.IsInfinity(maxWidth) ? widest : Math.Min(widest, maxWidth), totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0, y = 0, lineHeight = 0;
        bool lineHasItems = false;

        foreach (UIElement child in Children)
        {
            Size size = child.DesiredSize;
            if (lineHasItems && x + HorizontalSpacing + size.Width > finalSize.Width)
            {
                x = 0;
                y += lineHeight + VerticalSpacing;
                lineHeight = 0;
                lineHasItems = false;
            }

            if (lineHasItems)
            {
                x += HorizontalSpacing;
            }

            child.Arrange(new Rect(x, y, size.Width, size.Height));
            x += size.Width;
            lineHeight = Math.Max(lineHeight, size.Height);
            lineHasItems = true;
        }

        return finalSize;
    }
}
