using Microsoft.UI.Xaml.Media.Imaging;

namespace NeonSift.WinUiTrial;

/// <summary>Thumbnails from the engine as pictures the window can draw. The last few hundred are kept.</summary>
internal static class Pictures
{
    private const int Kept = 300;       // about 100 MB of 384-pixel pictures at the most
    private static readonly Dictionary<string, LinkedListNode<(string Key, BitmapImage Picture)>> s_byKey = [];
    private static readonly LinkedList<(string Key, BitmapImage Picture)> s_recent = new();

    public static BitmapImage? Ready(string key)
    {
        if (!s_byKey.TryGetValue(key, out var node))
        {
            return null;
        }

        s_recent.Remove(node);
        s_recent.AddFirst(node);
        return node.Value.Picture;
    }

    public static async Task<BitmapImage> LoadAsync(string key, bool keep, CancellationToken cancellationToken)
    {
        var bytes = await Trial.Http.GetByteArrayAsync(new Uri(Trial.Client.GetThumbnailUrl(key), UriKind.RelativeOrAbsolute), cancellationToken);
        var picture = new BitmapImage();
        using (var stream = new MemoryStream(bytes))
        {
            await picture.SetSourceAsync(stream.AsRandomAccessStream());
        }

        if (keep && !s_byKey.ContainsKey(key))
        {
            s_byKey[key] = s_recent.AddFirst((key, picture));
            if (s_recent.Count > Kept)
            {
                s_byKey.Remove(s_recent.Last!.Value.Key);
                s_recent.RemoveLast();
            }
        }

        return picture;
    }
}
