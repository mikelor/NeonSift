using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NeonSift.Contracts;
using NeonSift.Presentation;

namespace NeonSift.WindowsApp;

/// <summary>
/// The button on the map for a group of photos. What belongs to it is in fields of its own:
/// compiled ahead of time, an object read back from XAML (a Tag, a RenderTransform, a style by
/// its key) may not cast to what it is, and no warning says so.
/// </summary>
internal sealed partial class MapMarker : Button
{
    private readonly TranslateTransform _move = new();
    private double _half = 16;

    public MapMarker(Style style)
    {
        Style = style;
        RenderTransform = _move;
        SizeChanged += (_, e) =>
        {
            // Its middle stays where the group is, however wide its number is.
            var half = e.NewSize.Width / 2;
            (_move.X, _half) = (_move.X + _half - half, half);
        };
    }

    public MapGroup? Group { get; private set; }

    public void Show(MapGroup group)
    {
        if (Group == group)
        {
            return;
        }

        Group = group;
        Content = MapText.Short(group.Count);
        var name = MapText.Marker(group);
        AutomationProperties.SetName(this, name);
        ToolTipService.SetToolTip(this, name);
    }

    public void PutAt(double x, double y) => (_move.X, _move.Y) = (x - _half, y - 16);
}
