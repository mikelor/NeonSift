using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace NeonSift.WindowsApp;

/// <summary>
/// The line between the folders and the photos, to drag or to move with the arrow keys.
/// WinUI has none of its own.
/// </summary>
public sealed partial class Divider : UserControl
{
    private double? _from;

    /// <summary>Moved by this many pixels; negative to the left.</summary>
    public event EventHandler<double>? Dragged;

    public Divider()
    {
        Width = 8;
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        Content = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, "Width of the folder list. Left and right arrows change it.");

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
        KeyDown += (_, e) =>
        {
            if (e.Key is VirtualKey.Left or VirtualKey.Right)
            {
                Dragged?.Invoke(this, e.Key == VirtualKey.Left ? -24 : 24);
                e.Handled = true;
            }
        };
    }

    // From the window, not from this: this moves with the pointer.
    private static double X(PointerRoutedEventArgs e) => e.GetCurrentPoint(null).Position.X;
}
