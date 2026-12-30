using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NeonSift.Contracts;
using NeonSift.Presentation;

namespace NeonSift.WindowsApp;

/// <summary>
/// One watched folder. Removing it takes two steps, and the second says what it does first:
/// the photos leave the catalog, the files stay. The words are <see cref="FoldersText"/>.
/// </summary>
public sealed partial class FolderRow : UserControl
{
    public FolderRow() => InitializeComponent();

    /// <summary>The second step was taken.</summary>
    internal event Action<RootInfo>? RemoveAsked;

    internal RootInfo? Root { get; private set; }

    /// <summary>Shows a folder as it is now. The step the person is at stays: a scan that counts photos must not take the question away.</summary>
    internal void Show(RootInfo root, IReadOnlyList<VolumeInfo> volumes)
    {
        Root = root;
        var where = FoldersText.Describe(root);
        Where.Text = where;
        State.Text = FoldersText.State(root, volumes);
        Warning.Text = FoldersText.BeforeRemoving(root);

        // Several folders each have these buttons: a screen reader hears which folder.
        AutomationProperties.SetName(Remove, $"Remove {where}");
        AutomationProperties.SetName(Really, $"Remove {where} from the catalog");
        AutomationProperties.SetName(Keep, $"Keep {where}");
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
        if (Root is { } root)
        {
            RemoveAsked?.Invoke(root);
        }
    }

    /// <summary>The removal did not happen: the question is put again.</summary>
    internal void Again() => Really.IsEnabled = Keep.IsEnabled = true;
}
