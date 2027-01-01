using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace MapSpike.App;

/// <summary>
/// Keeps what belongs to it in fields of its own. Compiled ahead of time, an object read back from XAML
/// (a resource by its key, a Tag, a RenderTransform) may not cast to what it is, and no warning says so.
/// </summary>
internal sealed partial class MarkerButton : Button
{
    public const double PhotoSize = 60;
    private readonly ImageBrush? _picture;
    private readonly Border? _under;
    private readonly Border? _badge;
    private readonly TextBlock? _count;
    private readonly TranslateTransform _move = new();

    /// <param name="rim">What to draw the edges of a photo with; null for a marker that is a number only.</param>
    public MarkerButton(Style style, Border? rim)
    {
        Style = style;
        RenderTransform = _move;
        if (rim is null)
        {
            return;
        }

        (Width, Height) = (PhotoSize, PhotoSize);
        _picture = new ImageBrush { Stretch = Stretch.UniformToFill };
        _count = new TextBlock { FontSize = 11, Foreground = rim.BorderBrush };
        // A second sheet looks out from behind a group, so that it can be told from one photo without reading.
        _under = new Border { Background = rim.Background, BorderBrush = rim.BorderBrush, BorderThickness = new(1), CornerRadius = new(6), Margin = new(5, -4, -5, 4) };
        _badge = new Border
        {
            Background = rim.Background, BorderBrush = rim.BorderBrush, BorderThickness = new(1), CornerRadius = new(9), Padding = new(5, 0, 5, 1),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new(0, 0, -6, -6), Child = _count,
        };
        var photo = new Border { Background = rim.Background, CornerRadius = new(6) };
        var face = new Border { Background = _picture, BorderBrush = rim.BorderBrush, BorderThickness = new(2), CornerRadius = new(6) };
        Content = new Grid { Width = PhotoSize, Height = PhotoSize, Children = { _under, photo, face, _badge } };
    }

    public Cluster? Cluster { get; private set; }

    public PhotoPlace? Photo { get; private set; }

    /// <summary>The photo whose picture is on it, or on its way.</summary>
    public long? Pictured { get; set; }

    public bool TakesPicture => _picture is not null;

    public BitmapImage? Picture
    {
        set => _picture!.ImageSource = value;
    }

    public void PutAt(double x, double y) =>
        (_move.X, _move.Y) = _picture is null ? (x - Math.Max(32, ActualWidth) / 2, y - 16) : (x - PhotoSize / 2, y - PhotoSize / 2);

    public void Show(Cluster cluster)
    {
        Cluster = cluster;
        Photo = null;
        Label(cluster.Count, string.Create(CultureInfo.CurrentCulture, $"{cluster.Count:N0} {(cluster.Count == 1 ? "photo" : "photos")} near {Place(cluster.Latitude, cluster.Longitude)}"));
    }

    public void Show(PhotoPlace photo)
    {
        Photo = photo;
        Cluster = null;
        Label(1, string.Create(CultureInfo.CurrentCulture, $"Photo {photo.Id} near {Place(photo.Latitude, photo.Longitude)}"));
    }

    /// <summary>The last of a web, for the photos that had no room in it.</summary>
    public void ShowMore(int more)
    {
        (Photo, Cluster) = (null, null);
        Label(more, string.Create(CultureInfo.CurrentCulture, $"{more:N0} more photos"));
        _count!.Text = "+" + Short(more);
    }

    public static string Place(double latitude, double longitude) =>
        string.Create(CultureInfo.CurrentCulture, $"{latitude:F2}, {(longitude + 540) % 360 - 180:F2}");

    private static string Short(int count) => count switch
    {
        < 1000 => count.ToString(CultureInfo.CurrentCulture),
        < 10_000 => (count / 1000.0).ToString("0.0", CultureInfo.CurrentCulture) + "K",
        _ => (count / 1000).ToString(CultureInfo.CurrentCulture) + "K",
    };

    private void Label(int count, string name)
    {
        if (_picture is null)
        {
            Content = Short(count);
        }
        else
        {
            _count!.Text = Short(count);
            _under!.Visibility = _badge!.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
        }

        AutomationProperties.SetName(this, name);
    }
}

/// <summary>The last few hundred pictures of one kind, ready for the window to draw.</summary>
internal sealed class Pictures<TKey>(int kept) where TKey : struct
{
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, BitmapImage Picture)>> _byKey = [];
    private readonly LinkedList<(TKey Key, BitmapImage Picture)> _recent = new();

    public BitmapImage? Ready(TKey key)
    {
        if (!_byKey.TryGetValue(key, out var node))
        {
            return null;
        }

        _recent.Remove(node);
        _recent.AddFirst(node);
        return node.Value.Picture;
    }

    public void Keep(TKey key, BitmapImage picture)
    {
        if (_byKey.ContainsKey(key))
        {
            return;
        }

        _byKey[key] = _recent.AddFirst((key, picture));
        if (_recent.Count > kept)
        {
            _byKey.Remove(_recent.Last!.Value.Key);
            _recent.RemoveLast();
        }
    }
}
