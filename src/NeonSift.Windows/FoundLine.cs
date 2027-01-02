using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace NeonSift.WindowsApp;

/// <summary>
/// Three things in a line, above the photos: how many there are, the offer to search again, and what was just done.
/// The offer has a button, so it gets the room it needs; the count gives way to it and is cut short, and what is left
/// at the end is for the last. A Grid cannot say that: its columns are as wide as their text, or share what is left.
/// </summary>
public sealed partial class FoundLine : Panel
{
    // The offer first, then the count, then what was just done.
    private static readonly int[] s_byNeed = [1, 0, 2];

    /// <summary>Between two of them, where both are shown.</summary>
    public double Spacing { get; set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        var room = availableSize.Width;
        double used = 0, height = 0;
        foreach (var index in Children.Count == 3 ? s_byNeed : Enumerable.Range(0, Children.Count))
        {
            var child = Children[index];

            child.Measure(new Size(Math.Max(0, room - used), availableSize.Height));
            if (child.DesiredSize.Width > 0)
            {
                used += child.DesiredSize.Width + Spacing;
                height = Math.Max(height, child.DesiredSize.Height);
            }
        }

        return new Size(Math.Min(Math.Max(0, used - Spacing), room), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double at = 0;
        for (var i = 0; i < Children.Count; i++)
        {
            var child = Children[i];
            var left = Math.Max(0, finalSize.Width - at);
            var width = i == Children.Count - 1 ? left : Math.Min(child.DesiredSize.Width, left);
            child.Arrange(new Rect(at, 0, width, finalSize.Height));
            if (child.DesiredSize.Width > 0)
            {
                at += width + Spacing;
            }
        }

        return finalSize;
    }
}
