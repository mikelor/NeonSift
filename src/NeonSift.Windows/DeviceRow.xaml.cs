using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NeonSift.Contracts;
using NeonSift.Presentation;

namespace NeonSift.WindowsApp;

/// <summary>
/// One paired device. Removing it takes two steps, and the second says what it does first:
/// the device loses access at once. The words are <see cref="DevicesText"/>.
/// </summary>
public sealed partial class DeviceRow : UserControl
{
    public DeviceRow()
    {
        InitializeComponent();
        Warning.Text = DevicesText.BeforeRemoving;
    }

    /// <summary>The second step was taken.</summary>
    internal event Action<DeviceInfo>? RemoveAsked;

    internal DeviceInfo? Device { get; private set; }

    /// <summary>Shows a device as it is now. The step the person is at stays.</summary>
    internal void Show(DeviceInfo device, DateTimeOffset now)
    {
        Device = device;
        Called.Text = device.Name;
        State.Text = DevicesText.Describe(device, now);

        // Several devices each have these buttons: a screen reader hears which device.
        AutomationProperties.SetName(Remove, $"Remove {device.Name}");
        AutomationProperties.SetName(Really, $"Remove the device {device.Name}");
        AutomationProperties.SetName(Keep, $"Keep {device.Name}");
    }

    private void Ask(bool asking)
    {
        Remove.Visibility = asking ? Visibility.Collapsed : Visibility.Visible;
        Really.Visibility = Keep.Visibility = Warning.Visibility = asking ? Visibility.Visible : Visibility.Collapsed;

        // The keyboard goes with the question, to the answer that changes nothing.
        (asking ? Keep : Remove).Focus(FocusState.Programmatic);
    }

    private void OnRemove(object sender, RoutedEventArgs e) => Ask(true);

    private void OnKeep(object sender, RoutedEventArgs e) => Ask(false);

    private void OnReally(object sender, RoutedEventArgs e)
    {
        Really.IsEnabled = Keep.IsEnabled = false;     // once
        if (Device is { } device)
        {
            RemoveAsked?.Invoke(device);
        }
    }

    /// <summary>The removal did not happen: the question is put again.</summary>
    internal void Again() => Really.IsEnabled = Keep.IsEnabled = true;
}
