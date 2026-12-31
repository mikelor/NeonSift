using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NeonSift.Contracts;
using NeonSift.Presentation;

namespace NeonSift.WindowsApp;

/// <summary>
/// Draws one <see cref="DuplicateGroup"/>. What each line says is <see cref="DuplicatesText"/>'s.
/// The files are shown, never changed: the one thing to press is Show in Explorer.
/// </summary>
public sealed partial class DuplicateGroupView : UserControl
{
    private readonly Dictionary<DuplicateCopy, TextBlock> _said = [];
    private readonly List<Button> _reveals = [];

    internal DuplicateGroupView(DuplicateGroup group, Brush muted)
    {
        InitializeComponent();
        Group = group;
        Heading.Text = DuplicatesText.Heading(group);
        foreach (var copy in group.Copies)
        {
            Copies.Children.Add(Line(copy, muted));
        }
    }

    /// <summary>The person asked to see one of the files in Explorer.</summary>
    internal event Action<DuplicateCopy>? RevealAsked;

    internal DuplicateGroup Group { get; }

    /// <summary>The key of the picture every file of the group shares, when one has been made.</summary>
    internal string? PictureKey => Group.Copies.Select(copy => copy.Asset.ThumbnailKey).FirstOrDefault(key => key is not null);

    internal double PictureSide => 88;

    internal void Show(ImageSource picture) => Picture.Source = picture;

    /// <summary>Puts the keyboard on the first file's button that can be pressed. False when none can.</summary>
    internal bool FocusFirst() => _reveals.FirstOrDefault(reveal => reveal.IsEnabled)?.Focus(FocusState.Programmatic) ?? false;

    /// <summary>Says under one file why it could not be shown in Explorer, or takes that away when it could.</summary>
    internal void Say(DuplicateCopy copy, string? problem)
    {
        if (_said.TryGetValue(copy, out var said))
        {
            (said.Text, said.Visibility) = (problem ?? "", problem is null ? Visibility.Collapsed : Visibility.Visible);
        }
    }

    private Grid Line(DuplicateCopy copy, Brush muted)
    {
        var words = new StackPanel { Spacing = 1 };
        words.Children.Add(new TextBlock { Text = copy.Asset.FileName, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        words.Children.Add(new TextBlock { Text = DuplicatesText.Place(copy), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Foreground = muted });
        if (DuplicatesText.Changed(copy) is { } changed)
        {
            words.Children.Add(new TextBlock { Text = changed, TextWrapping = TextWrapping.Wrap, Foreground = muted });
        }

        var away = DuplicatesText.Away(copy);
        if (away is not null)
        {
            words.Children.Add(new TextBlock { Text = away, TextWrapping = TextWrapping.Wrap });
        }

        // Read out when it changes: it is the answer to the button beside it.
        var said = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        AutomationProperties.SetLiveSetting(said, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
        words.Children.Add(said);
        _said[copy] = said;

        var reveal = new Button { Content = "Show in Explorer", IsEnabled = away is null, VerticalAlignment = VerticalAlignment.Top };
        AutomationProperties.SetName(reveal, DuplicatesText.RevealName(copy));
        reveal.Click += (_, _) => RevealAsked?.Invoke(copy);
        _reveals.Add(reveal);

        var line = new Grid { ColumnSpacing = 12 };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(reveal, 1);
        line.Children.Add(words);
        line.Children.Add(reveal);
        return line;
    }
}
