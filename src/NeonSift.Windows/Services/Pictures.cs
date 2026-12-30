using Microsoft.UI.Xaml.Media.Imaging;

namespace NeonSift.WindowsApp.Services;

/// <summary>
/// Thumbnails and previews from the engine as pictures the window can draw. The last few
/// hundred thumbnails are kept, so scrolling back shows them at once; that is about 100 MB
/// at the most, and it does not grow with the library. Use it from the window's thread.
/// </summary>
internal sealed class Pictures(Backend backend)
{
    private const int Kept = 300;
    private readonly Dictionary<string, LinkedListNode<(string Key, BitmapImage Picture)>> _byKey = [];
    private readonly LinkedList<(string Key, BitmapImage Picture)> _recent = new();

    /// <summary>A picture that is already here, or null.</summary>
    public BitmapImage? Ready(string key)
    {
        if (!_byKey.TryGetValue(key, out var node))
        {
            return null;
        }

        _recent.Remove(node);
        _recent.AddFirst(node);
        return node.Value.Picture;
    }

    /// <param name="keep">Whether it is a thumbnail, to keep for the next time it is scrolled to.</param>
    public async Task<BitmapImage> LoadAsync(string key, bool keep, CancellationToken cancellationToken)
    {
        var bytes = await backend.Http.GetByteArrayAsync(new Uri(backend.Client.GetThumbnailUrl(key), UriKind.RelativeOrAbsolute), cancellationToken);
        var picture = new BitmapImage();
        using (var stream = new MemoryStream(bytes))
        {
            await picture.SetSourceAsync(stream.AsRandomAccessStream());
        }

        if (keep && !_byKey.ContainsKey(key))
        {
            _byKey[key] = _recent.AddFirst((key, picture));
            if (_recent.Count > Kept)
            {
                _byKey.Remove(_recent.Last!.Value.Key);
                _recent.RemoveLast();
            }
        }

        return picture;
    }
}
