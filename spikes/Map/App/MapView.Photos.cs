using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;

namespace MapSpike.App;

/// <summary>Photos on the map: a marker that is the photo, a web of them around a group, and a ring around one pointed at elsewhere.</summary>
public sealed partial class MapView
{
    private const int Inner = 8;
    private const int Outer = 14;
    private readonly Pictures<long> _thumbs = new(400);
    private readonly SemaphoreSlim _thumbLine = new(6);
    private readonly List<(MarkerButton Button, Line Thread, double X, double Y)> _web = [];
    private WorldPoint _webAt;
    private double _webZoom;
    private long _webOpened;
    private WorldPoint? _ring;
    private int _looks;

    /// <summary>Whether markers are photos, or numbers only.</summary>
    public bool ShowsPhotos { get; private set; } = true;

    /// <summary>A photo takes more room than a number, so fewer fit.</summary>
    public int PerTile => ShowsPhotos ? 3 : 4;

    public bool WebOpen => _web.Count > 0;

    public void Look(bool photos)
    {
        if (photos == ShowsPhotos)
        {
            return;
        }

        CloseWeb();
        ShowsPhotos = photos;
        _looks++;
        _markers.Clear();
        _spare.Clear();
        _places.Clear();
        Markers.Children.Clear();
        Page = null;
        StartFrames();
    }

    /// <summary>Points out a place, for a photo that is looked at beside the map.</summary>
    public void Point(PhotoPlace? photo)
    {
        _ring = photo is null ? null : WorldPoint.From(photo.Latitude, photo.Longitude);
        StartFrames();
    }

    /// <summary>Spreads a group's photos around it, each on a thread. At most 22; the last then stands for the rest.</summary>
    public void Spread(Cluster cluster, PhotoPage page)
    {
        CloseWeb();
        _webAt = WorldPoint.From(cluster.Latitude, cluster.Longitude);
        _webOpened = Stopwatch.GetTimestamp();
        var room = page.Total <= Inner ? Inner : Inner + Outer;
        var shown = page.Total > room ? room : page.Photos.Count;
        for (var i = 0; i < shown; i++)
        {
            var inner = i < Inner;
            var around = inner ? Math.Min(Inner, shown) : shown - Inner;
            var angle = Math.Tau * (inner ? i : i - Inner) / around - Math.PI / 2 + (inner ? 0 : Math.PI / Outer);
            var far = inner ? (shown <= Inner ? 110 : 100) : 190;
            var button = NewMarker(photo: true);
            if (i == shown - 1 && page.Total > shown)
            {
                button.ShowMore(page.Total - shown + 1);
                button.Click += (_, _) => MoreWanted?.Invoke(cluster);
            }
            else
            {
                button.Show(page.Photos[i]);
                button.Click += (sender, _) => PhotoOpened?.Invoke(((MarkerButton)sender).Photo!);
                Picture(button, page.Photos[i].Id);
            }

            var thread = new Line { Stroke = RimSample.Background, StrokeThickness = 2 };
            Threads.Children.Add(thread);
            Web.Children.Add(button);
            _web.Add((button, thread, far * Math.Cos(angle), far * Math.Sin(angle)));
        }

        // All of it has to be in view, or some of the photos could not be reached.
        var (x, y) = _view.ToScreen(_webAt);
        var need = (shown <= Inner ? 110 : 190) + 40.0;
        var (dx, dy) = (Inside(x, _view.Width) - x, Inside(y, _view.Height) - y);
        View = _view.Dragged(dx, dy);
        _webZoom = _view.Zoom;
        Markers.Opacity = 0.35;

        double Inside(double at, double size) => size < 2 * need ? size / 2 : Math.Clamp(at, need, size - need);
    }

    /// <returns>Whether there was one to close.</returns>
    public bool CloseWeb()
    {
        if (_web.Count == 0)
        {
            return false;
        }

        _web.Clear();
        Web.Children.Clear();
        Threads.Children.Clear();
        Markers.Opacity = 1;
        return true;
    }

    /// <param name="id">The photo to go back to; the first when it is not there.</param>
    public void FocusWeb(long? id = null) =>
        (_web.Find(each => each.Button.Photo?.Id == id && id is not null).Button ?? _web.FirstOrDefault().Button)?.Focus(FocusState.Programmatic);

    public async Task<BitmapImage?> ThumbAsync(long id)
    {
        if (_thumbs.Ready(id) is { } ready)
        {
            return ready;
        }

        await _thumbLine.WaitAsync();
        try
        {
            if (_thumbs.Ready(id) is { } meanwhile)
            {
                return meanwhile;
            }

            if (ThumbSource is not { } source || await source(id) is not { } bytes)
            {
                return null;
            }

            // Read at the size it is drawn: 400 of them at full size would be most of the app's memory.
            var picture = new BitmapImage { DecodePixelType = DecodePixelType.Logical, DecodePixelHeight = 120 };
            using var stream = new MemoryStream(bytes);
            await picture.SetSourceAsync(stream.AsRandomAccessStream());
            _thumbs.Keep(id, picture);
            return picture;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
        finally
        {
            _thumbLine.Release();
        }
    }

    private MarkerButton NewMarker(bool photo = false) => photo || ShowsPhotos ? new(PhotoSample.Style, RimSample) : new(MarkerSample.Style, null);

    private void Choose(Cluster cluster)
    {
        if (cluster.Count == 1)
        {
            PhotoOpened?.Invoke(new(cluster.FirstId, cluster.Longitude, cluster.Latitude));
        }
        else
        {
            Opened?.Invoke(cluster);
        }
    }

    private void ShowOn(MarkerButton button, Cluster cluster)
    {
        if (button.Cluster == cluster)
        {
            return;
        }

        button.Show(cluster);
        if (button.TakesPicture)
        {
            Picture(button, cluster.FirstId);
        }
    }

    private void Picture(MarkerButton button, long id)
    {
        if (button.Pictured == id)
        {
            return;
        }

        button.Pictured = id;
        button.Picture = _thumbs.Ready(id);
        Watched(LoadAsync());

        async Task LoadAsync()
        {
            await Task.Yield();
            // Gone again, or another's by now: a quick drag makes many of those, and none is fetched.
            if (button.Pictured == id && button.Visibility == Visibility.Visible && await ThumbAsync(id) is { } picture && button.Pictured == id)
            {
                button.Picture = picture;
            }
        }
    }

    private void PlaceWeb()
    {
        if (_web.Count == 0)
        {
            return;
        }

        if (Math.Abs(_view.Zoom - _webZoom) > 0.3)
        {
            CloseWeb();
            return;
        }

        var opened = _animate ? Math.Min(1, Stopwatch.GetElapsedTime(_webOpened).TotalSeconds / 0.22) : 1;
        var far = 1 - Math.Pow(1 - opened, 3);
        _stale |= opened < 1;
        var (x, y) = _view.ToScreen(_webAt);
        foreach (var (button, thread, dx, dy) in _web)
        {
            button.PutAt(x + dx * far, y + dy * far);
            (thread.X1, thread.Y1, thread.X2, thread.Y2) = (x, y, x + dx * far, y + dy * far);
        }
    }

    private void PlaceRing()
    {
        Ring.Visibility = _ring is null ? Visibility.Collapsed : Visibility.Visible;
        if (_ring is { } at)
        {
            var (x, y) = _view.ToScreen(at);
            (RingMove.X, RingMove.Y) = (x - 14, y - 14);
        }
    }
}
