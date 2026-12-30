using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NeonSift.Presentation;

namespace NeonSift.WindowsApp;

/// <summary>
/// Draws a <see cref="LicenseLine"/>. The texts are put on the screen when the line is opened
/// and taken off when it is closed: there are close to two hundred lines, and some notices
/// run to hundreds of kilobytes.
/// </summary>
public sealed partial class LicenseRow : UserControl
{
    private readonly LicenseLine _line;
    private readonly LicenseInventory _inventory;

    internal LicenseRow(LicenseLine line, LicenseInventory inventory)
    {
        (_line, _inventory) = (line, inventory);
        InitializeComponent();
        Called.Text = line.Name;
        By.Text = line.By;
        Kind.Text = line.License;
        AutomationProperties.SetName(Row, $"{line.Name}, {line.License}");
        AutomationProperties.SetName(TextBox, $"License of {line.Name}");
        AutomationProperties.SetName(NoticesBox, $"What {line.Name} is itself built from");
    }

    /// <summary>The line was opened: the screen closes the one that was open before.</summary>
    internal event Action<LicenseRow>? Opened;

    internal LicenseLine Line => _line;

    internal void Close() => Row.IsExpanded = false;

    private void OnExpanding(Expander sender, ExpanderExpandingEventArgs args)
    {
        Text.Text = _inventory.TextOf(_line.Text) ?? AboutText.NoText;
        ShowNotices(false);
        Opened?.Invoke(this);
    }

    private void OnCollapsed(Expander sender, ExpanderCollapsedEventArgs args)
    {
        Text.Text = "";
        ShowNotices(false);
    }

    private void OnNotices(object sender, RoutedEventArgs e) => ShowNotices(NoticesBox.Visibility == Visibility.Collapsed);

    private void ShowNotices(bool shown)
    {
        var has = _inventory.TextOf(_line.Notices) is not null;
        ReadNotices.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        ReadNotices.Content = shown ? $"Hide: what {_line.Name} is itself built from" : $"Read: what {_line.Name} is itself built from";
        Notices.Text = shown && has ? _inventory.TextOf(_line.Notices) : "";
        NoticesBox.Visibility = shown && has ? Visibility.Visible : Visibility.Collapsed;
    }
}
