using Microsoft.UI.Xaml.Media.Imaging;
using NeonSift.Client;
using NeonSift.Presentation;

namespace NeonSift.WindowsApp.Services;

/// <summary>The pictures as the engine serves them: the one place the app asks it for one.</summary>
internal sealed class EnginePictures(HttpClient http, INeonSiftClient client) : IPictureSource
{
    public Task<byte[]> GetAsync(string key, CancellationToken cancellationToken) =>
        http.GetByteArrayAsync(new Uri(client.GetThumbnailUrl(key), UriKind.RelativeOrAbsolute), cancellationToken);
}

/// <summary>
/// Thumbnails and previews as pictures the window can draw. A picture is decoded no larger
/// than the room it is drawn in (<see cref="PictureFit"/>): a thumbnail comes at 384 pixels
/// and a cell of the grid is 176 wide, so decoded whole it would hold several times the pixels
/// it shows. The last few hundred thumbnails are kept, so scrolling back shows them at once;
/// that does not grow with the library. What scrolling adds to the app's memory is in design 5.2.
/// Use it from the window's thread.
/// </summary>
internal sealed class Pictures(IPictureSource source)
{
    private const int Kept = 300;
    private const int Whole = int.MaxValue;
    private readonly Dictionary<string, LinkedListNode<Held>> _byKey = [];
    private readonly LinkedList<Held> _recent = new();

    /// <summary>A picture that is already here and is large enough, or null.</summary>
    /// <param name="side">The side, in pixels of the screen, of the square it is to cover; 0 when any size will do.</param>
    public BitmapImage? Ready(string key, int side = 0)
    {
        if (!_byKey.TryGetValue(key, out var node) || node.Value.Side < side)
        {
            return null;        // not here, or decoded for a smaller cell than the window has now
        }

        _recent.Remove(node);
        _recent.AddFirst(node);
        return node.Value.Picture;
    }

    /// <param name="side">The side, in pixels of the screen, of the square it is to cover; 0 for the whole picture.</param>
    /// <param name="keep">Whether it is a thumbnail, to keep for the next time it is scrolled to.</param>
    public async Task<BitmapImage> LoadAsync(string key, int side, bool keep, CancellationToken cancellationToken)
    {
        var bytes = await source.GetAsync(key, cancellationToken);
        var picture = new BitmapImage();
        var width = PictureFit.DecodeWidth(bytes, side);
        if (width > 0)
        {
            picture.DecodePixelType = DecodePixelType.Physical;
            picture.DecodePixelWidth = width;
        }

        using (var stream = new MemoryStream(bytes))
        {
            await picture.SetSourceAsync(stream.AsRandomAccessStream());
        }

        if (keep)
        {
            if (_byKey.Remove(key, out var before))
            {
                _recent.Remove(before);
            }

            _byKey[key] = _recent.AddFirst(new Held(key, picture, width > 0 ? side : Whole));
            if (_recent.Count > Kept)
            {
                _byKey.Remove(_recent.Last!.Value.Key);
                _recent.RemoveLast();
            }
        }

        return picture;
    }

    /// <param name="Side">The square it was decoded to cover.</param>
    private sealed record Held(string Key, BitmapImage Picture, int Side);
}
