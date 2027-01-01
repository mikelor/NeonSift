using Microsoft.UI.Xaml.Media.Imaging;
using NeonSift.Presentation;

namespace NeonSift.WindowsApp.Services;

/// <summary>
/// One place on the screen that shows one thumbnail after another: a cell of the grid, a photo on the map.
/// A picture that is here is there at once; another is fetched, and tried again for as long as the
/// place stands for it. Use it from the window's thread.
/// </summary>
/// <param name="show">Draws the picture, or nothing until there is one.</param>
internal sealed class PicturePlace(Action<BitmapImage?> show)
{
    private CancellationTokenSource? _loading;

    /// <param name="key">The thumbnail's, or null for a photo that has none.</param>
    /// <param name="side">The side, in pixels of the screen, of the square it is to cover.</param>
    public void Show(Backend backend, string? key, int side)
    {
        Leave();
        var ready = key is null ? null : backend.Pictures.Ready(key, side);
        show(ready);
        if (key is not null && ready is null)
        {
            _ = LoadAsync(backend, key, side);
        }
    }

    /// <summary>The place stands for no photo now: nothing is fetched for it, and no picture held.</summary>
    public void Clear()
    {
        Leave();
        show(null);
    }

    private void Leave()
    {
        _loading?.Cancel();
        _loading = null;
    }

    private async Task LoadAsync(Backend backend, string key, int side)
    {
        var loading = _loading = CancellationTokenSource.CreateLinkedTokenSource(backend.Closing);
        try
        {
            for (var failures = 1; ; failures++)
            {
                try
                {
                    var picture = await backend.Pictures.LoadAsync(key, side, keep: true, loading.Token);
                    if (!loading.IsCancellationRequested)
                    {
                        show(picture);
                    }

                    return;
                }
                catch (Exception ex) when (Retries.IsPassing(ex, loading.Token))
                {
                    backend.Note($"A thumbnail could not be fetched (try {failures})", ex);
                }

                // For as long as this place shows this photo.
                await Task.Delay(Retries.PauseAfter(failures), loading.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // Out of view, or the window is closing.
        }
        catch (Exception ex)
        {
            backend.Note("A thumbnail could not be drawn", ex);       // not a picture; trying again would not help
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
