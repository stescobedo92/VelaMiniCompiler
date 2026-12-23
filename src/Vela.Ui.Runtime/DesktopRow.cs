using Avalonia;
using Avalonia.Controls;

namespace Vela.Ui;

/// <summary>
/// Places controls from side to side and starts another line when they do not fit. The ones that grow share the space that
/// the others leave, as <c>flex: 1 1 10rem</c> does in the browser.
/// </summary>
internal sealed class DesktopRow : Panel
{
    private const double Gap = 10;
    private const double GrowingWidth = 160;

    /// <summary>Whether a control takes the space that the others leave.</summary>
    public static readonly AttachedProperty<bool> GrowProperty = AvaloniaProperty.RegisterAttached<DesktopRow, Control, bool>("Grow");

    static DesktopRow() => AffectsParentMeasure<DesktopRow>(GrowProperty);

    protected override Size MeasureOverride(Size availableSize)
    {
        var (width, height) = (0.0, 0.0);
        foreach (var line in Lines(availableSize.Width))
        {
            var lineHeight = 0.0;
            for (var index = line.Start; index < line.End; index++)
            {
                var child = Children[index];
                if (child.IsVisible)
                {
                    if (child.GetValue(GrowProperty))
                    {
                        child.Measure(new Size(line.GrowingWidth, double.PositiveInfinity));
                    }

                    lineHeight = Math.Max(lineHeight, child.DesiredSize.Height);
                }
            }

            width = Math.Max(width, line.Width);
            height += lineHeight + (height > 0 ? Gap : 0);
        }

        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var y = 0.0;
        foreach (var line in Lines(finalSize.Width))
        {
            var (x, height) = (0.0, 0.0);
            for (var index = line.Start; index < line.End; index++)
            {
                height = Math.Max(height, Children[index].DesiredSize.Height);
            }

            for (var index = line.Start; index < line.End; index++)
            {
                var child = Children[index];
                if (child.IsVisible)
                {
                    var width = child.GetValue(GrowProperty) ? line.GrowingWidth : Math.Min(child.DesiredSize.Width, finalSize.Width);
                    child.Arrange(new Rect(x, y, width, height));
                    x += width + Gap;
                }
            }

            y += height + Gap;
        }

        return finalSize;
    }

    private IEnumerable<(int Start, int End, double Width, double GrowingWidth)> Lines(double available)
    {
        var start = 0;
        while (start < Children.Count)
        {
            var (end, used, growing) = (start, 0.0, 0);
            for (; end < Children.Count; end++)
            {
                var child = Children[end];
                if (!child.IsVisible)
                {
                    continue;
                }

                var grows = child.GetValue(GrowProperty);
                if (!grows)
                {
                    child.Measure(new Size(available, double.PositiveInfinity));
                }

                var width = grows ? Math.Min(GrowingWidth, available) : child.DesiredSize.Width;
                var next = used + width + (used > 0 ? Gap : 0);
                // Widths are rounded to pixels, so a line that fits exactly can exceed the limit by a fraction.
                if (used > 0 && next > available + 0.5)
                {
                    break;
                }

                used = next;
                growing += grows ? 1 : 0;
            }

            var free = growing == 0 || double.IsInfinity(available) ? 0 : Math.Max(0, available - used);
            yield return (start, end, growing == 0 ? used : used + free, growing == 0 ? 0 : Math.Min(GrowingWidth, available) + (free / growing));
            start = end;
        }
    }
}
