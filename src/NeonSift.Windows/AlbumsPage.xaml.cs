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
    private bool _pointed;              // the menu was asked for with the mouse or a finger, on an album or beside them
    private readonly Action _onContent;

    internal AlbumsPage(Backend backend)
    {
        Backend = backend;
        InitializeComponent();
        Title.Text = AlbumsText.Title;
        New.Content = NewHere.Content = AlbumsText.NewAlbum;
        Keep.Content = KeepText.Command;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Keep, KeepText.CommandName);
        KeepExport.Text = KeepText.ExportCommand;
        KeepImport.Text = KeepText.ImportCommand;

        // Raised on another thread, and for as long as the app runs: this screen listens only while it is shown.
        // A scan changes what an album shows: a cover gets its picture, a file goes missing or comes back.
        _onContent = () => DispatcherQueue.TryEnqueue(() =>
        {
            if (Opened.Content is null && Visibility == Visibility.Visible && !Backend.Closing.IsCancellationRequested)
            {
                _ = ListAsync();
            }
        });
        Loaded += (_, _) => backend.Library.ContentChanged += _onContent;
        Unloaded += (_, _) =>
        {
            backend.Library.ContentChanged -= _onContent;
            _listing.End();
        };
        _ = ListAsync();
    }

    internal Backend Backend { get; }

    /// <summary>The album that is open, as the photo grid it is shown in.</summary>
    internal LibraryPage? OpenAlbum => Opened.Content as LibraryPage;

    /// <summary>The person asked for a part of Settings from a message in an open album.</summary>
    internal event Action<SettingsPart>? SettingsAsked;

    /// <summary>The person asked for the map around a photo of an open album.</summary>
    internal event Action<AssetInfo>? NearAsked;

    /// <summary>The screen is shown again: albums may have been added to from Photos meanwhile.</summary>
    internal void Shown()
    {
        if (Opened.Content is LibraryPage open)
        {
            open.Renew();
        }
        else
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
    /// <param name="focus">The album to put the keyboard on.</param>
    /// <param name="keyboard">The keyboard is this screen's to place: what had it is gone.</param>
    private async Task ListAsync(long? focus = null, bool keyboard = false)
    {
        var turn = _listing.Begin(Backend.Closing);
        try
        {
            var albums = await Backend.Client.GetAlbumsAsync(turn.Token);
            if (!turn.IsLatest)
            {
                return;
            }

            // The same albums as before are left as they are: the list keeps its place and the keyboard.
            if (Tiles.ItemsSource is null || !albums.SequenceEqual(_albums))
            {
                _albums = albums;
                (_current, _menuOn) = (null, null);
                Tiles.ItemsSource = albums.Cast<object>().ToList();     // a list of plain objects: the grid takes no list of a type of ours
            }

            Count.Text = AlbumsText.Count(albums.Count);
            if (albums.Count == 0)
            {
                Tell(AlbumsText.NoneHeading, AlbumsText.NoneText, make: true);
                if (keyboard)
                {
                    NewHere.Focus(FocusState.Programmatic);
                }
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
                if (keyboard)
                {
                    Again.Focus(FocusState.Programmatic);
                }
            }
        }
        catch (Exception ex)
        {
            Backend.Report("The albums could not be shown", ex);
            if (turn.IsLatest)
            {
                Tell("The albums could not be shown", Backend.SeeLog, again: true);
                if (keyboard)
                {
                    Again.Focus(FocusState.Programmatic);
                }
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

    private void OnRightTapped(object sender, RightTappedRoutedEventArgs e) => (_menuOn, _pointed) = (AlbumAt(e.OriginalSource), true);

    private void OnMenuOpening(object? sender, object e)
    {
        if (!_pointed)
        {
            _menuOn ??= _current;       // opened from the keyboard: the album the keyboard is on
        }

        // Asked for beside the albums, the menu is for none of them.
        MenuOpen.IsEnabled = MenuRename.IsEnabled = MenuDelete.IsEnabled = _menuOn is not null;
    }

    private void OnMenuClosed(object? sender, object e) =>
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => (_menuOn, _pointed) = (null, false));      // after the command that was chosen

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
        page.NearAsked += photo => NearAsked?.Invoke(photo);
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
        _ = ListAsync(focus, keyboard: true);
    }

    // ---- to a file, and from one ----

    private bool _keeping;      // one picker at a time

    private async void OnExport(object sender, RoutedEventArgs e)
    {
        if (_keeping || AlbumDialogs.IsOpen)
        {
            return;
        }

        (_keeping, Keep.IsEnabled) = (true, false);
        try
        {
            if (await KeepActions.ExportAsync(XamlRoot, Backend) is { } said)
            {
                Live.Say(Said, said);
                ToolTipService.SetToolTip(Said, said);      // a path is long, and the line has one row
            }
        }
        finally
        {
            (_keeping, Keep.IsEnabled) = (false, true);
        }
    }

    private async void OnImport(object sender, RoutedEventArgs e)
    {
        if (_keeping || AlbumDialogs.IsOpen)
        {
            return;
        }

        (_keeping, Keep.IsEnabled) = (true, false);
        try
        {
            if (await KeepActions.ImportAsync(XamlRoot, Backend, working => Live.Say(Said, working)) is var (said, changed))
            {
                Live.Say(Said, said);
                ToolTipService.SetToolTip(Said, said);
                if (changed)
                {
                    await ListAsync();
                }
            }
        }
        finally
        {
            (_keeping, Keep.IsEnabled) = (false, true);
        }
    }

    // ---- making, renaming, deleting ----

    private async void OnNew(object sender, RoutedEventArgs e)
    {
        try
        {
            if (await AlbumDialogs.NameAsync(XamlRoot, Backend, AlbumsText.NewAlbum, AlbumsText.MakeButton, "",
                    async name => await Backend.Client.CreateAlbumAsync(name, Backend.Closing)) is { } made)
            {
                Live.Say(Said, AlbumsText.Made(made.Name));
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
            if (await AlbumDialogs.NameAsync(XamlRoot, Backend, AlbumsText.RenameHeading(album.Name), AlbumsText.RenameButton, album.Name,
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
                Live.Say(Said, AlbumsText.Renamed(album.Name, renamed.Name));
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
            if (Opened.Content is not null)
            {
                Leave(null);
                Live.Say(Said, AlbumsText.Deleted(album.Name));
            }
            else
            {
                Live.Say(Said, AlbumsText.Deleted(album.Name));
                New.Focus(FocusState.Programmatic);     // the album that had the keyboard is gone
                await ListAsync(keyboard: true);
            }
        }
        catch (OperationCanceledException)
        {
            // The window is closing.
        }
        catch (Exception ex) when (ex is NeonSift.Client.NeonSiftApiException || Retries.IsPassing(ex))
        {
            Backend.Note("An album could not be deleted", ex);
            Live.Say(Said, AlbumsText.Failure(AlbumsText.DeleteFailed, null));
        }
        catch (Exception ex)
        {
            Backend.Report("An album could not be deleted", ex);
            Live.Say(Said, AlbumsText.Failure(AlbumsText.DeleteFailed, Backend.SeeLog));
        }
    }
}
