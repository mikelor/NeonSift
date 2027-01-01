using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;
using Windows.UI.ViewManagement;

namespace MapSpike.App;

/// <summary>
/// A map: pictures of tiles under markers that stand for photos. It asks whoever holds it for both and
/// knows no address. Nothing runs while it is still: frames are taken only while something moves.
/// </summary>
public sealed partial class MapView : UserControl
{
    private const int AtOnce = 6;
    private const int MadeAFrame = 16;
    private readonly Dictionary<int, Layer> _layers = [];
    private readonly Dictionary<string, MarkerButton> _markers = [];
    private readonly List<(Cluster Cluster, WorldPoint At)> _places = [];
    private readonly Stack<MarkerButton> _spare = new();
    private readonly Dictionary<TileKey, int> _failures = [];
    private readonly HashSet<TileKey> _under = [];
    private readonly Pictures<TileKey> _pictures = new(400);
    private readonly bool _animate = new UISettings().AnimationsEnabled;
    private Viewport _view = new(WorldPoint.From(25, 0), 2, 0, 0);
    private (double X, double Y, double Zoom)? _zooming;
    private long _lastFrame;
    private bool _framing;
    private bool _stale = true;
    private bool _asking;
    private (double West, double North, double East, double South, int Zoom) _asked;
    private List<TileKey> _wanted = [];

    public MapView()
    {
        InitializeComponent();
        AutomationProperties.SetName(this, "Map of your photos. Arrow keys move it, plus and minus zoom.");
        Surface.ManipulationDelta += OnManipulated;
        Surface.PointerWheelChanged += OnWheel;
        Surface.DoubleTapped += (_, e) =>
        {
            var at = e.GetPosition(Surface);
            ZoomBy(1, at.X, at.Y);
        };
        Surface.Tapped += (_, _) =>
        {
            CloseWeb();
            Focus(FocusState.Pointer);
        };
        SizeChanged += (_, e) =>
        {
            Root.Clip = new RectangleGeometry { Rect = new(0, 0, e.NewSize.Width, e.NewSize.Height) };
            View = (_view with { Width = e.NewSize.Width, Height = e.NewSize.Height }).Held();
        };
        Unloaded += (_, _) => StopFrames();
    }

    /// <summary>A tile's picture, or null when there is none to be had now.</summary>
    public Func<TileKey, Task<byte[]?>>? TileSource { get; set; }

    /// <summary>The markers of a stretch of the world at a whole zoom.</summary>
    public Func<double, double, double, double, int, Task<ClusterPage?>>? ClusterSource { get; set; }

    /// <summary>A photo's small picture, or null.</summary>
    public Func<long, Task<byte[]?>>? ThumbSource { get; set; }

    /// <summary>One photo's marker was chosen, on the map or in a web.</summary>
    public event Action<PhotoPlace>? PhotoOpened;

    /// <summary>The last tile of a web: there are more than it shows.</summary>
    public event Action<Cluster>? MoreWanted;

    public event Action<Cluster>? Opened;

    public event Action? Moved;

    public Viewport View
    {
        get => _view;
        set
        {
            _view = value;
            StartFrames();
        }
    }

    public ClusterPage? Page { get; private set; }

    public int MarkersShown => _markers.Count;

    /// <summary>How much of the view has a tile of the right level, and how much has any picture, 0 to 1.</summary>
    public (double Sharp, double Any) Covered()
    {
        var level = Level;
        var tiles = _view.Tiles(level);
        var sharp = tiles.Count(tile => _layers.TryGetValue(level, out var layer) && layer.Images.ContainsKey(tile));
        var any = tiles.Count(tile => _layers.Values.Any(layer => layer.Covers(tile)));
        return tiles.Count == 0 ? (0, 0) : ((double)sharp / tiles.Count, (double)any / tiles.Count);
    }

    private int Level => Math.Clamp((int)Math.Round(_view.Zoom), 0, (int)Viewport.MaxZoom);

    public void ZoomBy(double by, double? x = null, double? y = null)
    {
        var to = Math.Clamp((_zooming?.Zoom ?? _view.Zoom) + by, 0, Viewport.MaxZoom);
        ZoomTo(to, x ?? _view.Width / 2, y ?? _view.Height / 2);
    }

    public void Show(Cluster cluster)
    {
        var (nw, se) = (WorldPoint.From(cluster.North, cluster.West), WorldPoint.From(cluster.South, cluster.East));
        _zooming = null;
        View = _view.Fitted(nw.X, nw.Y, se.X, se.Y);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new MapViewPeer(this);

    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        base.OnKeyDown(e);
        const double step = 120;
        var onMap = ReferenceEquals(e.OriginalSource, this);        // on a marker the arrows go to the next marker
        e.Handled = true;
        switch (e.Key)
        {
            case VirtualKey.Add or (VirtualKey)187: ZoomBy(1); break;
            case VirtualKey.Subtract or (VirtualKey)189: ZoomBy(-1); break;
            case VirtualKey.Left when onMap: View = _view.Dragged(step, 0); break;
            case VirtualKey.Right when onMap: View = _view.Dragged(-step, 0); break;
            case VirtualKey.Up when onMap: View = _view.Dragged(0, step); break;
            case VirtualKey.Down when onMap: View = _view.Dragged(0, -step); break;
            case VirtualKey.Escape when CloseWeb(): Focus(FocusState.Keyboard); break;
            case VirtualKey.Escape when !onMap: Focus(FocusState.Keyboard); break;
            default: e.Handled = false; break;
        }
    }

    private void ZoomTo(double zoom, double x, double y)
    {
        if (_animate)
        {
            _zooming = (x, y, zoom);
            StartFrames();
        }
        else
        {
            View = _view.ZoomedAt(x, y, zoom);
        }
    }

    private void OnZoomIn(object sender, RoutedEventArgs e) => ZoomBy(1);

    private void OnZoomOut(object sender, RoutedEventArgs e) => ZoomBy(-1);

    private void OnManipulated(object sender, ManipulationDeltaRoutedEventArgs e)
    {
        _zooming = null;
        var view = _view.Dragged(e.Delta.Translation.X, e.Delta.Translation.Y);
        View = e.Delta.Scale is > 0 and not 1 ? view.ZoomedAt(e.Position.X, e.Position.Y, view.Zoom + Math.Log2(e.Delta.Scale)) : view;
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Surface);
        var turned = point.Properties.MouseWheelDelta;
        // Two fingers on a touchpad move the map and a pinch, which arrives with Ctrl, zooms it. A mouse's wheel zooms.
        if (point.PointerDeviceType == PointerDeviceType.Touchpad && !e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control))
        {
            _zooming = null;
            View = point.Properties.IsHorizontalMouseWheel ? _view.Dragged(-turned, 0) : _view.Dragged(0, turned);
        }
        else if (!point.Properties.IsHorizontalMouseWheel)
        {
            ZoomBy(turned / 240.0, point.Position.X, point.Position.Y);
        }

        e.Handled = true;
    }

    private void StartFrames()
    {
        _stale = true;
        if (!_framing)
        {
            _framing = true;
            _lastFrame = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += OnFrame;
        }
    }

    private void StopFrames()
    {
        CompositionTarget.Rendering -= OnFrame;
        _framing = false;
    }

    private void OnFrame(object? sender, object e)
    {
        var passed = Stopwatch.GetElapsedTime(_lastFrame).TotalSeconds;
        _lastFrame = Stopwatch.GetTimestamp();
        if (_zooming is { } to)
        {
            var left = to.Zoom - _view.Zoom;
            var next = Math.Abs(left) < 0.005 ? to.Zoom : _view.Zoom + left * (1 - Math.Exp(-passed / 0.07));
            var before = _view.Zoom;
            _view = _view.ZoomedAt(to.X, to.Y, next);
            _stale = true;
            if (next == to.Zoom || _view.Zoom == before)
            {
                _zooming = null;
            }
        }

        if (_stale)
        {
            _stale = false;
            Draw();
        }
        else
        {
            StopFrames();
        }
    }

    private void Draw()
    {
        if (_view.Width <= 0 || _view.Height <= 0)
        {
            return;
        }

        var level = Level;
        if (!_layers.TryGetValue(level, out var layer))
        {
            _layers[level] = layer = new Layer(level, _view);
            TileLayers.Children.Add(layer.Canvas);
        }

        // The level in use on top, what stands in for it below.
        foreach (var each in _layers.Values)
        {
            Canvas.SetZIndex(each.Canvas, each.Level == level ? 100 : each.Level);
            each.Place(_view, XamlRoot?.RasterizationScale ?? 1);
        }

        _wanted = _view.Tiles(level);
        foreach (var tile in _wanted)
        {
            if (!layer.Images.ContainsKey(tile) && _pictures.Ready(tile.Wrapped) is { } picture)
            {
                layer.Add(tile, picture);
            }
        }

        layer.Keep(_view.Tiles(level, around: 1));
        DropOthers(level);
        if (_zooming is not { } to || (int)Math.Round(to.Zoom) == level)
        {
            Fetch();        // not for the levels a zoom only passes through: nobody would see them, and the provider pays
        }

        PlaceMarkers();
        PlaceWeb();
        PlaceRing();
        Watched(AskForMarkersAsync());
        Moved?.Invoke();
    }

    /// <summary>Other levels stay until this one covers the view, so that a zoom never shows bare ground it had a picture for.</summary>
    private void DropOthers(int level)
    {
        var whole = Covered().Sharp >= 1;
        foreach (var other in _layers.Values.Where(other => other.Level != level).ToArray())
        {
            if (whole || Math.Abs(other.Level - level) > 4)
            {
                TileLayers.Children.Remove(other.Canvas);
                _layers.Remove(other.Level);
            }
        }
    }

    private void Fetch()
    {
        foreach (var tile in _wanted)
        {
            if (_under.Count >= AtOnce)
            {
                return;
            }

            if (!_layers[tile.Zoom].Images.ContainsKey(tile) && _pictures.Ready(tile.Wrapped) is null && !_failures.ContainsKey(tile.Wrapped) && _under.Add(tile.Wrapped))
            {
                Watched(FetchAsync(tile.Wrapped));
            }
        }
    }

    private async Task FetchAsync(TileKey tile)
    {
        BitmapImage? picture = null;
        try
        {
            if (TileSource is { } source && await source(tile) is { } bytes)
            {
                picture = new BitmapImage();
                using var stream = new MemoryStream(bytes);
                await picture.SetSourceAsync(stream.AsRandomAccessStream());
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or System.Runtime.InteropServices.COMException)
        {
            picture = null;
        }

        _under.Remove(tile);
        if (picture is not null)
        {
            _pictures.Keep(tile, picture);
            _failures.Remove(tile);
            Say(null);
        }
        else
        {
            // Left alone for a while and then tried again, if it is still wanted.
            var times = _failures[tile] = _failures.GetValueOrDefault(tile) + 1;
            Say("The map's pictures cannot be loaded right now. Your photos are still in place.");
            Watched(RetryAsync(tile, TimeSpan.FromSeconds(Math.Min(15, Math.Pow(2, times - 1)))));
        }

        StartFrames();
    }

    private async Task RetryAsync(TileKey tile, TimeSpan after)
    {
        await Task.Delay(after);
        _failures.Remove(tile);
        if (_wanted.Any(wanted => wanted.Wrapped == tile))
        {
            StartFrames();
        }
    }

    /// <summary>A mistake in work nobody waits for ends the app and is written down, and does not leave a map without markers.</summary>
    private static async void Watched(Task work) => await work;

    private void Say(string? trouble)
    {
        if (TroubleText.Text != (trouble ?? ""))
        {
            TroubleText.Text = trouble ?? "";
            Trouble.Visibility = trouble is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private async Task AskForMarkersAsync()
    {
        var zoom = (int)Math.Floor(_view.Zoom);
        var inside = zoom == _asked.Zoom && _view.West >= _asked.West && _view.East <= _asked.East && Math.Max(0, _view.North) >= _asked.North && Math.Min(1, _view.South) <= _asked.South;
        if (_asking || (inside && Page is not null) || ClusterSource is not { } source)
        {
            return;
        }

        _asking = true;
        var looks = _looks;
        var (w, h) = ((_view.East - _view.West) / 2, (_view.South - _view.North) / 2);
        var stretch = (West: _view.West - w, North: Math.Max(0, _view.North - h), East: _view.East + w, South: Math.Min(1, _view.South + h), Zoom: zoom);
        ClusterPage? page = null;
        try
        {
            page = await source(stretch.West, stretch.North, stretch.East, stretch.South, zoom);
            if (looks != _looks)
            {
                page = null;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
        }

        if (page is null)
        {
            if (looks == _looks)
            {
                await Task.Delay(1000);
            }
        }
        else
        {
            _asked = stretch;
            Page = page;
            TakeMarkers(page);
        }

        _asking = false;
        StartFrames();      // the view may have moved on meanwhile
    }

    private void TakeMarkers(ClusterPage page)
    {
        _places.Clear();
        foreach (var cluster in page.Clusters)
        {
            _places.Add((cluster, WorldPoint.From(cluster.Latitude, cluster.Longitude)));
        }

        // Those of another zoom go; the same place with other photos in it keeps its button, and so the focus.
        var now = page.Clusters.Select(cluster => cluster.Key).ToHashSet();
        foreach (var key in _markers.Keys.Where(key => !now.Contains(key)).ToArray())
        {
            PutAway(key);
        }
    }

    /// <summary>
    /// A button for each marker in view and for no other: what cannot be seen must not be tabbed to or
    /// read out, and a button is the dear part. New ones come a few a frame, largest first.
    /// </summary>
    private void PlaceMarkers()
    {
        var made = 0;
        foreach (var (cluster, at) in _places)
        {
            var (x, y) = _view.ToScreen(at);
            var shown = x > -20 && y > -20 && x < _view.Width + 20 && y < _view.Height + 20;
            if (!_markers.TryGetValue(cluster.Key, out var button))
            {
                if (!shown)
                {
                    continue;
                }

                if (made == MadeAFrame)
                {
                    _stale = true;      // the rest in the next frame
                    continue;
                }

                made++;
                if (!_spare.TryPop(out button))
                {
                    button = NewMarker();
                    button.Click += (sender, _) => Choose(((MarkerButton)sender).Cluster!);
                    Markers.Children.Add(button);
                }

                button.Visibility = Visibility.Visible;
                _markers[cluster.Key] = button;
            }
            else if (!shown)
            {
                PutAway(cluster.Key);
                continue;
            }

            ShowOn(button, cluster);
            button.PutAt(x, y);
        }
    }

    private void PutAway(string key)
    {
        _markers.Remove(key, out var button);
        if (button!.FocusState != FocusState.Unfocused)
        {
            Focus(FocusState.Programmatic);
        }

        button.Visibility = Visibility.Collapsed;
        _spare.Push(button);
    }

    private sealed class Layer
    {
        private readonly int _originX;
        private readonly int _originY;
        private readonly CompositeTransform _transform = new();
        private double _side = Viewport.TileSize;

        public Layer(int level, Viewport view)
        {
            Level = level;
            // Counted from near the view: at zoom 19 the world is 134 million units across, more than a float holds.
            (_originX, _originY) = ((int)Math.Floor(view.Center.X * (1 << level)), (int)Math.Floor(view.Center.Y * (1 << level)));
            Canvas = new Canvas { RenderTransform = _transform };
        }

        public int Level { get; }

        public Canvas Canvas { get; }

        public Dictionary<TileKey, Image> Images { get; } = [];

        public void Add(TileKey tile, BitmapImage picture)
        {
            var image = new Image { Source = picture, Width = _side, Height = _side, Stretch = Stretch.Fill };
            Canvas.SetLeft(image, (tile.X - _originX) * Viewport.TileSize);
            Canvas.SetTop(image, (tile.Y - _originY) * Viewport.TileSize);
            Images[tile] = image;
            Canvas.Children.Add(image);
        }

        public void Keep(List<TileKey> tiles)
        {
            if (Images.Count <= tiles.Count)
            {
                return;
            }

            var keep = tiles.ToHashSet();
            foreach (var tile in Images.Keys.Where(tile => !keep.Contains(tile)).ToArray())
            {
                Canvas.Children.Remove(Images[tile]);
                Images.Remove(tile);
            }
        }

        /// <summary>Whether a tile of any level has a picture of this one's over the whole of it.</summary>
        public bool Covers(TileKey tile)
        {
            var up = tile.Zoom - Level;
            if (up >= 0)
            {
                return Images.ContainsKey(new(Level, tile.X >> up, tile.Y >> up));
            }

            var side = 1 << -up;
            for (var i = 0; i < side * side; i++)
            {
                if (!Images.ContainsKey(new(Level, tile.X * side + i % side, tile.Y * side + i / side)))
                {
                    return false;
                }
            }

            return true;
        }

        public void Place(Viewport view, double pixels)
        {
            var across = (double)(1 << Level);
            var scale = view.WorldSize / (Viewport.TileSize * across);
            var (x, y) = view.ToScreen(new(_originX / across, _originY / across));
            if (Math.Abs(scale - 1) < 1e-6)
            {
                // On whole pixels at a whole zoom: text in the pictures is sharp only there.
                (x, y) = (Math.Round(x * pixels) / pixels, Math.Round(y * pixels) / pixels);
            }

            // At a zoom in between each tile reaches a little under the next, or the ground shows as a line between them.
            var side = Math.Abs(scale - 1) < 1e-6 ? Viewport.TileSize : Viewport.TileSize + 1.0;
            if (side != _side)
            {
                _side = side;
                foreach (var image in Images.Values)
                {
                    (image.Width, image.Height) = (side, side);
                }
            }

            (_transform.ScaleX, _transform.ScaleY, _transform.TranslateX, _transform.TranslateY) = (scale, scale, x, y);
        }
    }

    private sealed partial class MapViewPeer(MapView owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Pane;

        protected override string GetClassNameCore() => nameof(MapView);

        protected override string GetLocalizedControlTypeCore() => "map";

        protected override bool IsControlElementCore() => true;

        protected override bool IsContentElementCore() => true;
    }
}
