using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using NeonSift.Contracts;
using NeonSift.Presentation;
using NeonSift.WindowsApp.Services;
using Windows.System;

namespace NeonSift.WindowsApp;

/// <summary>
/// The albums (F2.12): the list of them, and one of them open as the photo grid with its
/// search, filters and viewer (<see cref="LibraryPage"/>, within the album). Making, renaming
/// and deleting are asked in <see cref="AlbumDialogs"/>; what is said is <see cref="AlbumsText"/>'s.
/// Deleting an album deletes no photo, and says so before it does.
/// </summary>
public sealed partial class AlbumsPage : UserControl
{
    private readonly Latest _listing = new();
    private IReadOnlyList<AlbumInfo> _albums = [];
    private AlbumInfo? _current;        // the album the keyboard is on
    private AlbumInfo? _menuOn;

    internal AlbumsPage(Backend backend)
    {
        Backend = backend;
        InitializeComponent();
        Title.Text = AlbumsText.Title;
        New.Content = NewHere.Content = AlbumsText.NewAlbum;
        Unloaded += (_, _) => _listing.End();
        _ = ListAsync();
    }

    internal Backend Backend { get; }

    /// <summary>The album that is open, as the photo grid it is shown in.</summary>
    internal LibraryPage? OpenAlbum => Opened.Content as LibraryPage;

    /// <summary>The person asked for a part of Settings from a message in an open album.</summary>
    internal event Action<SettingsPart>? SettingsAsked;

    /// <summary>The screen is shown again: albums may have been added to from Photos meanwhile.</summary>
    internal void Shown()
    {
        if (Opened.Content is null)
        {
            _ = ListAsync();
        }
    }

    internal void TakeKeyboard()
    {
        if (Opened.Content is LibraryPage open)
        {
            open.TakeKeyboard();
        }
        else
        {
            (_albums.Count > 0 ? (Control)Tiles : New).Focus(FocusState.Programmatic);
        }
    }

    // Nothing may leave this: it is not awaited.
    private async Task ListAsync(long? focus = null)
    {
        var turn = _listing.Begin(Backend.Closing);
        try
        {
            var albums = await Backend.Client.GetAlbumsAsync(turn.Token);
            if (!turn.IsLatest)
            {
                return;
            }

            _albums = albums;
            (_current, _menuOn) = (null, null);
            Tiles.ItemsSource = albums.Cast<object>().ToList();     // a list of plain objects: the grid takes no list of a type of ours
            Count.Text = albums.Count switch { 0 => "", 1 => "1 album", _ => $"{albums.Count:N0} albums" };
            if (albums.Count == 0)
            {
                Tell(AlbumsText.NoneHeading, AlbumsText.NoneText, make: true);
            }
            else
            {
                Tell(null, null);
                if (focus is { } id && albums.ToList().FindIndex(album => album.AlbumId == id) is >= 0 and var at)
                {
                    _ = FocusAsync(at);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Asked again, or the window is closing.
        }
        catch (Exception ex) when (ex is NeonSift.Client.NeonSiftApiException || Retries.IsPassing(ex))
        {
            Backend.Note("The albums could not be listed", ex);
            if (turn.IsLatest)
            {
                Tell("The engine is not answering", "NeonSift could not reach its engine. It may be starting.", again: true);
            }
        }
        catch (Exception ex)
        {
            Backend.Report("The albums could not be shown", ex);
            if (turn.IsLatest)
            {
                Tell("The albums could not be shown", Backend.SeeLog, again: true);
            }
        }
    }

    private void Tell(string? heading, string? text, bool again = false, bool make = false)
    {
        Message.Visibility = heading is null ? Visibility.Collapsed : Visibility.Visible;
        Tiles.Visibility = heading is null ? Visibility.Visible : Visibility.Collapsed;
        (MessageHeading.Text, MessageText.Text) = (heading ?? "", text ?? "");
        Again.Visibility = again ? Visibility.Visible : Visibility.Collapsed;
        NewHere.Visibility = make ? Visibility.Visible : Visibility.Collapsed;
        New.Visibility = make || again ? Visibility.Collapsed : Visibility.Visible;      // one button that makes an album, not two
    }

    // Puts the keyboard on an album once the list has laid it out.
    private async Task FocusAsync(int index)
    {
        Tiles.StartBringItemIntoView(index, new BringIntoViewOptions { AnimationDesired = false });
        for (var tries = 0; tries < 20; tries++)
        {
            if (Tiles.ScrollView?.Content is ItemsRepeater repeater && repeater.TryGetElement(index) is Control tile)
            {
                tile.Focus(FocusState.Programmatic);
                return;
            }

            await Task.Delay(25);
        }

        Tiles.Focus(FocusState.Programmatic);
    }

    private void OnAgain(object sender, RoutedEventArgs e) => _ = ListAsync();

    private static AlbumInfo? AlbumAt(object? source)
    {
        for (var at = source as DependencyObject; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            switch (at)
            {
                case AlbumTile { Album: { } album }:
                    return album;
                case ItemContainer { Child: AlbumTile { Album: { } inside } }:
                    return inside;
            }
        }

        return null;
    }

    private void OnTilesFocus(object sender, RoutedEventArgs e) => _current = AlbumAt(e.OriginalSource) ?? _current;

    private void OnInvoked(ItemsView sender, ItemsViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is AlbumInfo album)
        {
            Open(album);
        }
    }

    private void OnTilesKey(object sender, KeyRoutedEventArgs e)
    {
        if (_current is not { } album)
        {
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.F2:
                _ = RenameAsync(album);
                break;
            case VirtualKey.Delete:
                _ = DeleteAsync(album);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void OnRightTapped(object sender, RightTappedRoutedEventArgs e) => _menuOn = AlbumAt(e.OriginalSource);

    private void OnMenuOpening(object? sender, object e)
    {
        _menuOn ??= _current;       // opened from the keyboard
        MenuOpen.IsEnabled = MenuRename.IsEnabled = MenuDelete.IsEnabled = _menuOn is not null;
    }

    private void OnMenuClosed(object? sender, object e) =>
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _menuOn = null);      // after the command that was chosen

    private void OnMenuOpen(object sender, RoutedEventArgs e)
    {
        if (_menuOn is { } album)
        {
            Open(album);
        }
    }

    private void OnMenuRename(object sender, RoutedEventArgs e)
    {
        if (_menuOn is { } album)
        {
            _ = RenameAsync(album);
        }
    }

    private void OnMenuDelete(object sender, RoutedEventArgs e)
    {
        if (_menuOn is { } album)
        {
            _ = DeleteAsync(album);
        }
    }

    // ---- one album ----

    private void Open(AlbumInfo album)
    {
        var page = new LibraryPage(Backend, album: album);
        page.LeaveAsked += () => Leave(album.AlbumId);
        page.SettingsAsked += part => SettingsAsked?.Invoke(part);
        page.RenameAsked += shown => _ = RenameAsync(shown);
        page.DeleteAsked += shown => _ = DeleteAsync(shown);
        Opened.Content = page;
        (Opened.Visibility, List.Visibility) = (Visibility.Visible, Visibility.Collapsed);
        Said.Text = "";
        page.Loaded += (_, _) => page.TakeKeyboard();
    }

    // Back to the list, asked for again: the album's count and cover may be others now.
    private void Leave(long? focus)
    {
        Opened.Content = null;
        (Opened.Visibility, List.Visibility) = (Visibility.Collapsed, Visibility.Visible);
        New.Focus(FocusState.Programmatic);     // until the album left is laid out again
        _ = ListAsync(focus);
    }

    // ---- making, renaming, deleting ----

    private async void OnNew(object sender, RoutedEventArgs e)
    {
        try
        {
            if (await AlbumDialogs.NameAsync(XamlRoot, Backend, AlbumsText.NewAlbum, "Make album", "",
                    async name => await Backend.Client.CreateAlbumAsync(name, Backend.Closing)) is { } made)
            {
                Said.Text = $"Made the album “{made.Name}”. Select photos in Photos and choose Add to album.";
                await ListAsync(made.AlbumId);
            }
        }
        catch (Exception ex)
        {
            // Nobody awaits this. The dialog says what it can; this is what it did not expect.
            Backend.Report("An album could not be made", ex);
        }
    }

    // Nothing may leave these: they are not awaited.
    private async Task RenameAsync(AlbumInfo album)
    {
        try
        {
            if (await AlbumDialogs.NameAsync(XamlRoot, Backend, $"Rename “{album.Name}”", "Rename", album.Name,
                    name => Backend.Client.RenameAlbumAsync(album.AlbumId, name, Backend.Closing)) is not { } renamed)
            {
                return;
            }

            if (Opened.Content is LibraryPage open && open.Album?.AlbumId == renamed.AlbumId)
            {
                open.Renamed(renamed);
            }
            else
            {
                await ListAsync(renamed.AlbumId);
            }
        }
        catch (Exception ex)
        {
            Backend.Report("An album could not be renamed", ex);
        }
    }

    private async Task DeleteAsync(AlbumInfo album)
    {
        try
        {
            if (!await AlbumDialogs.ConfirmDeleteAsync(XamlRoot, album))
            {
                return;
            }

            // Gone already is deleted too: the person wanted it gone.
            await Backend.Client.DeleteAlbumAsync(album.AlbumId, Backend.Closing);
            Said.Text = AlbumsText.Deleted(album.Name);
            if (Opened.Content is not null)
            {
                Leave(null);
            }
            else
            {
                New.Focus(FocusState.Programmatic);     // the album that had the keyboard is gone
                await ListAsync();
            }
        }
        catch (OperationCanceledException)
        {
            // The window is closing.
        }
        catch (Exception ex) when (ex is NeonSift.Client.NeonSiftApiException || Retries.IsPassing(ex))
        {
            Backend.Note("An album could not be deleted", ex);
            Said.Text = "The album could not be deleted. Try again.";
        }
        catch (Exception ex)
        {
            Backend.Report("An album could not be deleted", ex);
            Said.Text = $"The album could not be deleted. {Backend.SeeLog}";
        }
    }
}
