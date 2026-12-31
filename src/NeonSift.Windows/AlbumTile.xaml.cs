using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NeonSift.Contracts;
using NeonSift.Presentation;

namespace NeonSift.WindowsApp;

/// <summary>What one album draws in the list of albums. The list gives each tile its album as its data context.</summary>
public sealed partial class AlbumTile : UserControl
{
    private const int Side = 320;       // the cover is decoded for a tile at most this wide, on any screen
    private AlbumsPage? _page;
    private CancellationTokenSource? _loading;

    public AlbumTile()
    {
        InitializeComponent();
        DataContextChanged += (_, e) => Show(e.NewValue as AlbumInfo);
        Loaded += (_, _) =>
        {
            for (var at = VisualTreeHelper.GetParent(this); at is not null && _page is null; at = VisualTreeHelper.GetParent(at))
            {
                _page = at as AlbumsPage;
            }

            Show(DataContext as AlbumInfo);
        };
        Unloaded += (_, _) =>
        {
            Show(null);
            _page = null;
        };
    }

    internal AlbumInfo? Album { get; private set; }

    private void Show(AlbumInfo? album)
    {
        _loading?.Cancel();
        _loading = null;
        Album = _page is null ? null : album;
        if (Album is null)
        {
            Cover.Source = null;
            return;
        }

        AlbumName.Text = Album.Name;
        Photos.Text = LibraryText.Photos(Album.Photos);
        ToolTipService.SetToolTip(this, Album.Name);
        for (var at = VisualTreeHelper.GetParent(this); at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (at is ItemContainer container)
            {
                AutomationProperties.SetName(container, AlbumsText.Label(Album));
                break;
            }
        }

        var key = Album.Cover?.ThumbnailKey;
        NoCover.Visibility = key is null ? Visibility.Visible : Visibility.Collapsed;
        Cover.Source = key is null ? null : _page!.Backend.Pictures.Ready(key, Side);
        if (key is not null && Cover.Source is null)
        {
            _ = LoadAsync(_page!.Backend, key);
        }
    }

    private async Task LoadAsync(Services.Backend backend, string key)
    {
        var loading = _loading = CancellationTokenSource.CreateLinkedTokenSource(backend.Closing);
        try
        {
            for (var failures = 1; ; failures++)
            {
                try
                {
                    var picture = await backend.Pictures.LoadAsync(key, Side, keep: true, loading.Token);
                    if (!loading.IsCancellationRequested)
                    {
                        Cover.Source = picture;
                    }

                    return;
                }
                catch (Exception ex) when (Retries.IsPassing(ex, loading.Token))
                {
                    backend.Note($"An album's cover could not be fetched (try {failures})", ex);
                }

                await Task.Delay(Retries.PauseAfter(failures), loading.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // Scrolled past, another album here now, or the window is closing.
        }
        catch (Exception ex)
        {
            backend.Note("An album's cover could not be drawn", ex);
        }
        finally
        {
            loading.Dispose();
            if (_loading == loading)
            {
                _loading = null;
            }
        }
    }
}
