using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace NeonSift.WinUiTrial;

/// <summary>The line between tree and photos, to drag. WinUI has none of its own; the Community Toolkit does.</summary>
public sealed partial class Divider : Grid
{
    private double? _from;

    public event EventHandler<double>? Dragged;

    public Divider()
    {
        Width = 8;
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
        PointerPressed += (_, e) => _from = CapturePointer(e.Pointer) ? X(e) : null;
        PointerReleased += (_, e) => ReleasePointerCapture(e.Pointer);
        PointerCaptureLost += (_, _) => _from = null;
        PointerMoved += (_, e) =>
        {
            if (_from is { } from)
            {
                _from = X(e);
                Dragged?.Invoke(this, X(e) - from);
            }
        };
    }

    // From the window, not from this: this moves with the pointer.
    private static double X(PointerRoutedEventArgs e) => e.GetCurrentPoint(null).Position.X;
}
