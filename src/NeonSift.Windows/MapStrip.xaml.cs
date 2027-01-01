using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NeonSift.Contracts;
using NeonSift.Presentation;
using NeonSift.WindowsApp.Services;

namespace NeonSift.WindowsApp;

/// <summary>
/// The photos of a group of the map, for any number of them: only those in view are made and fetched.
/// The first choice of a photo points out its place on the map, the second opens it.
/// </summary>
public sealed partial class MapStrip : UserControl
{
    private readonly List<StripCell> _cells = [];
    private PhotoList? _list;
    private int _pointing;

    public MapStrip()
    {
        InitializeComponent();
        (Hint.Text, Closer.Content, Shut.Content) = (MapText.StripHint, MapText.StripCloser, MapText.StripClose);
        AutomationProperties.SetName(Photos, MapText.StripName);
        AutomationProperties.SetName(Shut, MapText.StripCloseAloud);       // the window has a Close too
    }

    /// <summary>A photo was chosen: where it is should be seen. Null when none is any more.</summary>
    internal event Action<AssetInfo?>? Pointed;

    /// <summary>It was chosen again, to be opened: its place in the list.</summary>
    internal event Action<int>? OpenAsked;

    internal event Action<MapGroup>? CloserAsked;

    internal event Action? CloseAsked;

    internal Backend? Backend { get; private set; }

    /// <summary>The group whose photos are shown; null while it is closed.</summary>
    internal MapGroup? Group { get; private set; }

    internal PhotoSlot? Chosen => Photos.SelectedItem as PhotoSlot;

    /// <summary>Whether the keyboard is on something in it.</summary>
    internal bool HasKeyboard =>
        new Control?[] { Photos, Closer, Shut }.Concat(_cells.Select(cell => cell.Container)).Any(each => each is not null && each.FocusState != FocusState.Unfocused);

    internal void Open(Backend backend, MapGroup group, PhotoList list)
    {
        Forget();
        (Backend, Group, _list) = (backend, group, list);
        list.Pages.CountChanged += Count;
        Visibility = Visibility.Visible;
        Photos.ItemsSource = list;
        Count();
    }

    internal void Close()
    {
        Forget();
        Visibility = Visibility.Collapsed;
        Photos.ItemsSource = null;
    }

    /// <summary>Offers to zoom in on the group, or not: photos at one spot, or in one house, are one group however close.</summary>
    internal void OfferCloser(bool offered)
    {
        if (Closer.IsEnabled != offered)
        {
            if (!offered && Closer.FocusState != FocusState.Unfocused)
            {
                Shut.Focus(FocusState.Programmatic);        // or the keyboard would be left nowhere
            }

            Closer.IsEnabled = offered;
        }
    }

    /// <summary>Points out a photo's place, without the keyboard.</summary>
    internal void Choose(int index)
    {
        if (_list is { } list && index < list.Count)
        {
            Photos.SelectedItem = list.Pages.At(index);
            Photos.ScrollIntoView(Photos.SelectedItem);
        }
    }

    /// <summary>The library changed: the photo in the chosen place may be another.</summary>
    internal async void Point()
    {
        var mine = ++_pointing;
        try
        {
            if (Chosen is { } slot)
            {
                await slot.Pages.NeedAsync(slot.Index);     // it was scrolled to, and chosen before its page was here
            }

            if (mine == _pointing && Group is not null)
            {
                Pointed?.Invoke(Chosen?.Asset);
            }
        }
        catch (Exception ex)
        {
            Backend?.Report("Where a photo is could not be shown on the map", ex);
        }
    }

    /// <summary>Puts the keyboard on a photo, bringing it into view first.</summary>
    /// <param name="choose">Whether to point it out too: the one last looked at, back from the viewer.</param>
    internal async Task FocusAsync(int index, bool choose)
    {
        if (_list is not { Count: > 0 } list)
        {
            return;
        }

        var slot = list.Pages.At(Math.Min(index, list.Count - 1));
        if (choose)
        {
            Photos.SelectedItem = slot;
        }

        Photos.ScrollIntoView(slot);
        for (var tries = 0; tries < 20 && _list == list; tries++)
        {
            if (_cells.Find(cell => cell.Slot == slot)?.Container is { } container)
            {
                container.Focus(FocusState.Programmatic);
                return;
            }

            await Task.Delay(25);       // the list has not laid it out yet
        }

        if (_list == list)
        {
            Photos.Focus(FocusState.Programmatic);
        }
    }

    internal void Entered(StripCell cell) => _cells.Add(cell);

    internal void Left(StripCell cell) => _cells.Remove(cell);

    private void Forget()
    {
        _pointing++;
        if (_list is { } before)
        {
            before.Pages.CountChanged -= Count;
        }

        (Group, _list) = (null, null);
    }

    private void Count()
    {
        if (_list is { } list)
        {
            Live.Say(Heading, MapText.Here(list.Count));
        }
    }

    private void OnSelected(object sender, SelectionChangedEventArgs e)
    {
        foreach (var cell in _cells)
        {
            cell.ShowChoice();
        }

        Point();
    }

    // Said before the click selects the photo, so that the one selected already is one that is chosen again.
    private void OnPhoto(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not PhotoSlot slot)
        {
            return;
        }

        if (MapChoice.Opens(slot.Index, Chosen?.Index))
        {
            OpenAsked?.Invoke(slot.Index);
        }
        else
        {
            Photos.SelectedItem = slot;     // Enter does not by itself
        }
    }

    private void OnCloser(object sender, RoutedEventArgs e)
    {
        if (Group is { } group)
        {
            CloserAsked?.Invoke(group);
        }
    }

    private void OnShut(object sender, RoutedEventArgs e) => CloseAsked?.Invoke();
}
