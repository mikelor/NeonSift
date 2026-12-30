using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NeonSift.Presentation;

namespace NeonSift.WindowsApp;

/// <summary>
/// Draws a <see cref="SetupCard"/>, which decides everything said here and is tested. This
/// only puts it on the screen, and keeps the keyboard somewhere when the button that had it
/// goes away.
/// </summary>
public sealed partial class SetupCardView : UserControl
{
    private SetupCard? _card;

    public SetupCardView() => InitializeComponent();

    /// <summary>A button was pressed.</summary>
    internal event Action<SetupStep>? Asked;

    /// <param name="card">Null when there is nothing to say, and nothing is shown.</param>
    /// <param name="busy">Whether an answer is being waited for: nothing else is taken meanwhile.</param>
    internal void Show(SetupCard? card, bool busy)
    {
        var hadKeyboard = new[] { Lead, Plain, Quiet }.Any(button => button.FocusState != FocusState.Unfocused);
        var before = _card;
        _card = card;
        Visibility = Seen(card is not null);
        if (card is null)
        {
            return;
        }

        Heading.Text = card.Heading;
        AutomationProperties.SetName(this, card.Heading);

        // Made anew only when they differ: text someone is reading, or has selected, stays put.
        if (before is null || !before.Says.SequenceEqual(card.Says))
        {
            Says.Children.Clear();
            foreach (var paragraph in card.Says)
            {
                Says.Children.Add(new TextBlock { Text = paragraph, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
            }
        }

        Says.Visibility = Seen(card.Says.Count > 0);

        var links = card.Links ?? [];
        if (before is null || !(before.Links ?? []).SequenceEqual(links))
        {
            Links.Children.Clear();
            foreach (var link in links)
            {
                // Opens in the person's browser, and only when they choose it.
                Links.Children.Add(new HyperlinkButton { Content = link.Label, NavigateUri = link.Address, Padding = new Thickness(0, 4, 0, 4) });
            }
        }

        Links.Visibility = Seen(links.Count > 0);

        Put(Status, card.Status);
        Put(Problem, card.Problem);
        Put(Aside, card.Aside);

        Progress.Visibility = Seen(card.Progress is not null);
        Progress.IsIndeterminate = card.Progress is < 0;
        Progress.Value = card.Progress is >= 0 and var done ? done : 0;
        AutomationProperties.SetName(Progress, card.Heading);

        Offer(Lead, card.Main is { Leads: true } ? card.Main : null, busy);
        Offer(Plain, card.Main is { Leads: false } ? card.Main : null, busy);
        Offer(Quiet, card.Quiet, busy);
        Buttons.Visibility = Seen(card.Main is not null || card.Quiet is not null);

        // The button that was pressed is gone: the keyboard goes to what there is to press now.
        if (hadKeyboard && new[] { Lead, Plain, Quiet }.All(button => button.FocusState == FocusState.Unfocused || button.Visibility == Visibility.Collapsed))
        {
            new[] { Lead, Plain, Quiet }.FirstOrDefault(button => button.Visibility == Visibility.Visible && button.IsEnabled)?.Focus(FocusState.Programmatic);
        }
    }

    /// <summary>Puts the keyboard on what the card suggests doing, for someone sent here to do it.</summary>
    internal void TakeKeyboard() =>
        new[] { Lead, Plain, Quiet }.FirstOrDefault(button => button.Visibility == Visibility.Visible && button.IsEnabled)?.Focus(FocusState.Programmatic);

    private static void Put(TextBlock where, string? text)
    {
        if (where.Text != (text ?? ""))
        {
            where.Text = text ?? "";
        }

        where.Visibility = Seen(text is { Length: > 0 });
    }

    private static void Offer(Button button, SetupButton? what, bool busy)
    {
        button.Visibility = Seen(what is not null);
        button.IsEnabled = !busy;
        if (what is not null)
        {
            button.Content = what.Label;
        }
    }

    private static Visibility Seen(bool seen) => seen ? Visibility.Visible : Visibility.Collapsed;

    private void OnMain(object sender, RoutedEventArgs e)
    {
        if (_card?.Main is { } main)
        {
            Asked?.Invoke(main.Step);
        }
    }

    private void OnQuiet(object sender, RoutedEventArgs e)
    {
        if (_card?.Quiet is { } quiet)
        {
            Asked?.Invoke(quiet.Step);
        }
    }
}
