using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace TsundereRoute.UI.Pages.PingTracer;

/// <summary>Lays children left to right and starts a new line when one does not fit.</summary>
public sealed partial class WrapRow : Panel
{
    public double ColumnGap { get; set; } = 16;

    public double RowGap { get; set; } = 2;

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (UIElement child in Children)
        {
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        }

        return Flow(availableSize.Width, arrange: false);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Flow(finalSize.Width, arrange: true);
        return finalSize;
    }

    private Size Flow(double maxWidth, bool arrange)
    {
        List<UIElement> row = new();
        double x = 0;
        double y = 0;
        double rowHeight = 0;
        double width = 0;

        // A whole line is arranged at once so its children can center on the line's height.
        void ArrangeRow()
        {
            double left = 0;
            foreach (UIElement child in row)
            {
                child.Arrange(new Rect(left, y, child.DesiredSize.Width, rowHeight));
                left += child.DesiredSize.Width + ColumnGap;
            }

            row.Clear();
        }

        foreach (UIElement child in Children)
        {
            Size size = child.DesiredSize;
            if (x > 0 && x + size.Width > maxWidth)
            {
                if (arrange)
                {
                    ArrangeRow();
                }

                x = 0;
                y += rowHeight + RowGap;
                rowHeight = 0;
            }

            row.Add(child);
            width = Math.Max(width, x + size.Width);
            x += size.Width + ColumnGap;
            rowHeight = Math.Max(rowHeight, size.Height);
        }

        if (arrange)
        {
            ArrangeRow();
        }

        return new Size(width, y + rowHeight);
    }
}
