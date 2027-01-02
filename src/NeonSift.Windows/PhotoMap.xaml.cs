using System.Diagnostics;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using NeonSift.Contracts;
using NeonSift.Presentation;
using NeonSift.WindowsApp.Services;
using Windows.System;
using Windows.UI.ViewManagement;

namespace NeonSift.WindowsApp;

/// <summary>
/// A map of NeonSift's own, with no web view (design 11.12): pictures under buttons that are photos and
/// groups of them, and a small group spread out around its place. It asks whoever holds it for the map's pictures and is
/// given the groups; it knows no address. How it moves, where it rests and which pictures are asked for when are in <c>NeonSift.Presentation</c>,
/// where they are tested. Nothing runs while it is still: frames are taken only while something moves.
/// </summary>
public sealed partial class PhotoMap : UserControl
{
    /// <summary>A button is the dear part: a few hundred made at once would be seen as a stop.</summary>
    private const int MadeAFrame = 16;

    /// <summary>A screen of 3840 by 2160 shows about 170. Each is a quarter of a megabyte, and the engine has them all.</summary>
    private const int KeptPictures = 250;

    /// <summary>Between a photo and what lies over the map.</summary>
    private const double Gap = 8;

    private readonly bool _animates;
    private readonly MapMotion _motion;
    private readonly MapTileLine _line = new(TimeProvider.System);
    private readonly Dictionary<int, Level> _levels = [];
    private readonly Dictionary<MapTile, LinkedListNode<(MapTile Tile, BitmapImage Picture)>> _pictures = [];
    private readonly LinkedList<(MapTile Tile, BitmapImage Picture)> _recent = new();
    private readonly Dictionary<MapTile, CancellationTokenSource> _coming = [];
    private readonly Dictionary<(string Id, int Turn), MapMarker> _markers = [];
    private readonly Stack<MapMarker> _spare = new();
    private readonly List<(MapMarker Photo, Line Thread, double X, double Y)> _web = [];
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _again;
    private List<(MapGroup Group, MapPoint At)> _groups = [];
    private List<MapTile> _wanted = [];
    private Func<MapTile, CancellationToken, Task<byte[]?>>? _source;
    private MapViewport? _said;
    private Backend? _backend;
    private int _chosenTurn;    // the copy of the world whose marker was chosen last
    private MapPoint _webAt;
    private double _webZoom;
    private long _webOpened;
    private MapWebLayout? _layout;      // of the web that is open
    private PhotoPages? _webPages;
    private bool _dims;
    private double _coveredAbove;
    private (double Latitude, double Longitude)? _pointedOut;
    private MapPoint? _ring;
    private MapPoint? _held;    // what stays in view when the map's size changes, until the person moves the map
    private long _lastFrame;
    private bool _framing;
    private bool _stale;
    private bool _whole;        // every picture in view was there when it was last drawn

    public PhotoMap()
    {
        _animates = new UISettings().AnimationsEnabled;
        _motion = new MapMotion(_animates);
        InitializeComponent();
        AutomationProperties.SetName(this, MapText.Aloud);
        _again = DispatcherQueue.CreateTimer();
        _again.IsRepeating = false;
        _again.Tick += (_, _) => Redraw();
        Surface.ManipulationStarted += (_, _) => _motion.Hold();
        Surface.ManipulationDelta += OnManipulated;
        Surface.ManipulationCompleted += (_, _) =>
        {
            _motion.Release();
            Redraw();
        };
        Surface.PointerWheelChanged += OnWheel;
        Surface.DoubleTapped += (_, e) =>
        {
            var at = e.GetPosition(Surface);
            _motion.ZoomBy(1, at.X, at.Y);
            ByHand();
        };
        Surface.Tapped += (_, _) =>
        {
            CloseWeb();
            Focus(FocusState.Pointer);
        };
        SizeChanged += (_, e) =>
        {
            Root.Clip = new RectangleGeometry { Rect = new(0, 0, e.NewSize.Width, e.NewSize.Height) };
            if (e.NewSize is { Width: > 0, Height: > 0 })
            {
                _motion.Size(e.NewSize.Width, e.NewSize.Height);
                FitWeb();
                Hold();
                Redraw();
            }
        };
        Unloaded += (_, _) =>
        {
            _again.Stop();
            StopFrames();
            Leave(_ => true);
            foreach (var marker in _markers.Values.Concat(_web.Select(each => each.Photo)))
            {
                marker.Clear();
            }
        };
    }

    /// <summary>A group, or one photo, was chosen: with the mouse, a finger, Enter or a screen reader.</summary>
    internal event Action<MapGroup>? Chosen;

    /// <summary>A photo of the group that is spread out was chosen: its place in the list.</summary>
    internal event Action<int>? PhotoChosen;

    /// <summary>The stack of a group that is spread out was chosen: all of its photos are to be shown.</summary>
    internal event Action<MapGroup>? MoreChosen;

    /// <summary>A group was spread out on the map, or taken away again, which the map also does by itself.</summary>
    internal event Action? WebChanged;

    /// <summary>The person moved the map or zoomed it, and not something beside it that was chosen.</summary>
    internal event Action? HandMoved;

    /// <summary>Another part of the world is shown, or at another zoom. Said once for each frame at most.</summary>
    internal event Action<MapViewport>? Moved;

    /// <summary>Whether the last picture asked for came. Said for each.</summary>
    internal event Action<bool>? PictureCame;

    /// <summary>Every picture in view is here. Said when that comes to be so.</summary>
    internal event Action? Covered;

    /// <summary>Something went wrong that nobody expected, for the log.</summary>
    internal event Action<Exception>? WentWrong;

    /// <summary>What is shown.</summary>
    internal MapViewport View => _motion.View;

    /// <summary>The group that is spread out on the map, if one is.</summary>
    internal MapGroup? WebOf { get; private set; }

    /// <summary>The photo of the group spread out that has the keyboard, if one does. On the stack it is the first of those.</summary>
    internal AssetInfo? WebKeyboard => _web.Find(each => each.Photo.FocusState != FocusState.Unfocused).Photo?.Asset;

    /// <summary>How much of the map something of the screen's own lies over, from the top down. A web moves out from under it, or closes when it cannot.</summary>
    internal double CoveredAbove
    {
        get => _coveredAbove;
        set
        {
            if (value != _coveredAbove)
            {
                _coveredAbove = value;
                FitWeb();
                Hold();
                Redraw();
            }
        }
    }

    // The zoom buttons are at the right, and whose the map is at the bottom.
    private MapEdges Edges => new(Gap, Gap + _coveredAbove, Gap + Zooms.ActualWidth + Zooms.Margin.Right, Gap + (Credit.Visibility == Visibility.Visible ? Credit.ActualHeight : 0));

    /// <summary>Whether anybody can see the map. While not, no picture is asked for, and none that failed is tried again.</summary>
    internal bool IsWatched
    {
        get => _line.IsWatched;
        set
        {
            _line.IsWatched = value;
            if (value)
            {
                Redraw();
            }
            else
            {
                _again.Stop();
                Leave(_ => true);
            }
        }
    }

    /// <summary>Said once, before anything is shown: where the photos' thumbnails come from.</summary>
    internal void Start(Backend backend) => _backend = backend;

    /// <summary>Opens where another map was, for the screen that takes that one's place when the engine starts again.</summary>
    internal void OpenAt(MapViewport view) => _motion.OpenAt(view.Center, view.Zoom);

    /// <summary>Goes to a place at once, close enough to see what is around it.</summary>
    internal void GoTo(double latitude, double longitude)
    {
        _held = null;
        _motion.GoTo(MapPoint.From(latitude, longitude), MapMotion.Around);
        Redraw();
    }

    /// <summary>
    /// Shows the map with the pictures of this source, or with none: the markers are then on plain
    /// ground. The ones of a source before are gone from the screen and from memory.
    /// </summary>
    internal void UsePictures(Func<MapTile, CancellationToken, Task<byte[]?>>? source, int maxZoom)
    {
        Leave(_ => true);
        _line.Forget();
        _pictures.Clear();
        _recent.Clear();
        _levels.Clear();
        Levels.Children.Clear();
        _whole = false;
        _source = source;
        _motion.Limit(maxZoom);
        Redraw();
    }

    /// <param name="credit">What the map has to say of whose it is; null for a map without pictures, which is nobody's.</param>
    internal void ShowCredit(string? credit, string? address)
    {
        Credit.Visibility = credit is null ? Visibility.Collapsed : Visibility.Visible;
        // An address that is none leaves the words, which are what has to be there.
        var link = Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" ? uri : null;
        CreditLink.Content = CreditText.Text = credit ?? "";
        CreditLink.NavigateUri = link;
        (CreditLink.Visibility, CreditText.Visibility) = link is null ? (Visibility.Collapsed, Visibility.Visible) : (Visibility.Visible, Visibility.Collapsed);
    }

    /// <summary>The groups to mark. A group that is there already keeps its button, and so the keyboard.</summary>
    internal void Show(IReadOnlyList<MapGroup> groups)
    {
        _groups = [.. groups.Select(group => (group, MapPoint.From(group.Latitude, group.Longitude)))];
        var now = groups.Select(group => group.Id).ToHashSet();
        foreach (var key in _markers.Keys.Where(key => !now.Contains(key.Id)).ToArray())
        {
            PutAway(key);
        }

        Redraw();
    }

    /// <summary>Whether <see cref="Closer"/> would go anywhere from here.</summary>
    internal bool CanGoCloser(MapGroup group) => _motion.CanGoCloser(group.Area);

    /// <summary>Zooms until the group comes apart. False when it would not, however close.</summary>
    internal bool Closer(MapGroup group)
    {
        var goes = _motion.Closer(group.Area);
        Redraw();
        return goes;
    }

    /// <summary>Puts the keyboard on a group's marker, or on the map when it is not in view.</summary>
    internal void FocusOn(MapGroup? group)
    {
        var marker = group is null ? null
            : _markers.GetValueOrDefault((group.Id, _chosenTurn)) ?? _markers.FirstOrDefault(each => each.Key.Id == group.Id).Value;
        (marker ?? (Control)this).Focus(FocusState.Programmatic);
    }

    /// <summary>
    /// Spreads a group's photos around it, each on a thread, as many as there is room for; a stack stands for the others. The
    /// map moves so that all of it is in view: a photo that is not could not be chosen. For a group that is spread out already
    /// it shows the photos as they are now.
    /// </summary>
    /// <returns>False when there is no room at all, and nothing is spread out.</returns>
    internal bool Spread(MapGroup group, PhotoPages pages)
    {
        var again = WebOf?.Id == group.Id;
        if (_backend is not { } backend || pages.Count == 0)
        {
            return false;
        }

        MapMarker? focused = null;
        long? on = null;        // the photo that has the keyboard, in the web that is laid out anew
        if (again && _layout is { } before && before.Suits(pages.Count))
        {
            _layout = before with { Count = pages.Count };
        }
        else
        {
            on = again ? WebKeyboard?.AssetId : null;
            CloseWeb();
            var at = MapPoint.From(group.Latitude, group.Longitude);
            _webAt = at with { X = at.X + _chosenTurn };
            _layout = MapWeb.Fit(pages.Count, (across, down) => _motion.Bring(_webAt, across, down, Edges, wholly: true));
            if (_layout is null)
            {
                return false;
            }


            _dims = !new AccessibilitySettings().HighContrast;      // there a color mixed with what is behind is none of the person's
            (WebOf, _webPages, _webZoom, _webOpened) = (group, pages, View.Zoom, again ? 0 : Stopwatch.GetTimestamp());
            WebChanged?.Invoke();
            foreach (var (x, y) in _layout.Places)
            {
                var index = _web.Count;
                var photo = new MapMarker();
                AutomationProperties.SetPositionInSet(photo, index + 1);
                AutomationProperties.SetSizeOfSet(photo, _layout.Places.Count);
                photo.Click += (_, _) => OnWebPhoto(index);
                var thread = new Line { Stroke = ThreadSample.BorderBrush, StrokeThickness = 2 };
                Threads.Children.Add(thread);
                Web.Children.Add(photo);
                _web.Add((photo, thread, x, y));
            }
        }

        for (var index = 0; index < _web.Count; index++)
        {
            var asset = pages.At(index).Asset;
            var photo = _web[index].Photo;
            if (index < _layout.Photos)
            {
                photo.Show(backend, asset);
            }
            else
            {
                photo.ShowMore(backend, asset, _layout.More, _layout.Count);
            }

            if (on is not null && (asset?.AssetId == on || index == _web.Count - 1))
            {
                focused ??= photo;      // the last one when the photo has no place any more
            }
        }

        focused?.Focus(FocusState.Programmatic);

        Redraw();
        return true;
    }

    /// <summary>Takes the photos of a group that is spread out away again. The keyboard, if it is on one, goes to the group.</summary>
    internal void CloseWeb()
    {
        if (WebOf is not { } group)
        {
            return;
        }

        if (_web.Exists(each => each.Photo.FocusState != FocusState.Unfocused))
        {
            FocusOn(group);
        }

        (WebOf, _webPages) = (null, null);
        foreach (var (photo, _, _, _) in _web)
        {
            photo.Clear();
        }

        _web.Clear();
        Web.Children.Clear();
        Threads.Children.Clear();
        WebChanged?.Invoke();
        Redraw();
    }

    /// <summary>Puts the keyboard on a photo of the group that is spread out, on the stack when it is one of those, or on the map when none is.</summary>
    internal void FocusWeb(int index)
    {
        if (_web.Count > 0)
        {
            _web[Math.Clamp(index, 0, _web.Count - 1)].Photo.Focus(FocusState.Programmatic);
        }
        else
        {
            Focus(FocusState.Programmatic);
        }
    }

    /// <summary>Rings the place a photo was taken at; null takes the ring away.</summary>
    /// <param name="bring">Whether the map moves so that it is in view.</param>
    internal void PointOut(AssetInfo? photo, bool bring = true)
    {
        (double, double)? place = photo is { Latitude: { } latitude, Longitude: { } longitude } ? (latitude, longitude) : null;
        if (place == _pointedOut)
        {
            return;     // said again as the library changed: the person may have moved the map since
        }

        _pointedOut = place;
        _ring = place is var (north, east) ? Nearest(MapPoint.From(north, east)) : null;
        if (bring)
        {
            _held = _ring ?? _held;
            Hold();
        }

        Redraw();
    }

    /// <summary>
    /// Keeps a group in view when the map gets smaller, as it does when its photos are shown beside it; null for none. Once the
    /// person moves the map it is where they want it, and stays there whatever its size.
    /// </summary>
    internal void KeepInView(MapGroup? group)
    {
        _held = null;
        if (group is not null)
        {
            var at = MapPoint.From(group.Latitude, group.Longitude);
            _held = at with { X = at.X + _chosenTurn };
        }

        Hold();
        Redraw();
    }

    private void OnWebPhoto(int index)
    {
        if (_layout is { More: > 0 } layout && index >= layout.Photos && WebOf is { } group)
        {
            MoreChosen?.Invoke(group);
        }
        else
        {
            PhotoChosen?.Invoke(index);
        }
    }

    private void FitWeb()
    {
        if (WebOf is { } group && _webPages is { } pages && _layout is { } layout && !_motion.Bring(_webAt, layout.Across, layout.Down, Edges, wholly: true))
        {
            // Some of its photos could not be reached any more: laid out anew with fewer, or closed when there is no room at all.
            _layout = null;
            Spread(group, pages);
        }
    }

    private void Hold()
    {
        if (_held is { } at)
        {
            _motion.Bring(at, 36, Edges, wholly: false);
        }
    }

    // The copy of a place nearest to what is shown.
    private MapPoint Nearest(MapPoint at) => at with { X = at.X + Math.Round(View.Center.X - at.X) };

    protected override AutomationPeer OnCreateAutomationPeer() => new PhotoMapPeer(this);

    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        base.OnKeyDown(e);
        const double step = 120;
        var onMap = ReferenceEquals(e.OriginalSource, this);        // on a marker the arrows go to the next marker
        switch (e.Key)
        {
            case VirtualKey.Add or (VirtualKey)187: _motion.ZoomBy(1); break;
            case VirtualKey.Subtract or (VirtualKey)189: _motion.ZoomBy(-1); break;
            case VirtualKey.Left when onMap: _motion.Drag(step, 0); break;
            case VirtualKey.Right when onMap: _motion.Drag(-step, 0); break;
            case VirtualKey.Up when onMap: _motion.Drag(0, step); break;
            case VirtualKey.Down when onMap: _motion.Drag(0, -step); break;
            case VirtualKey.Escape when WebOf is { } group:
                CloseWeb();
                FocusOn(group);
                break;
            case VirtualKey.Escape when !onMap: Focus(FocusState.Keyboard); break;
            default: return;
        }

        e.Handled = true;
        if (e.Key != VirtualKey.Escape)
        {
            ByHand();
        }
    }

    private void ByHand()
    {
        _held = null;
        HandMoved?.Invoke();
        Redraw();
    }

    // Around the group and back to where it began, whichever arrow goes on.
    private void OnWebKey(object sender, KeyRoutedEventArgs e)
    {
        var by = e.Key switch
        {
            VirtualKey.Right or VirtualKey.Down => 1,
            VirtualKey.Left or VirtualKey.Up => -1,
            _ => 0,
        };
        var at = _web.FindIndex(each => each.Photo.FocusState != FocusState.Unfocused);
        if (by != 0 && at >= 0)
        {
            _web[(at + by + _web.Count) % _web.Count].Photo.Focus(FocusState.Keyboard);
            e.Handled = true;
        }
    }

    private void OnZoomIn(object sender, RoutedEventArgs e)
    {
        _motion.ZoomBy(1);
        ByHand();
    }

    private void OnZoomOut(object sender, RoutedEventArgs e)
    {
        _motion.ZoomBy(-1);
        ByHand();
    }

    private void OnManipulated(object sender, ManipulationDeltaRoutedEventArgs e)
    {
        _motion.Drag(e.Delta.Translation.X, e.Delta.Translation.Y);
        _motion.Pinch(e.Delta.Scale, e.Position.X, e.Position.Y);
        ByHand();
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Surface);
        var (turned, sideways) = (point.Properties.MouseWheelDelta, point.Properties.IsHorizontalMouseWheel);
        var touchpad = point.PointerDeviceType == PointerDeviceType.Touchpad;
        // Two fingers on a touchpad move the map and a pinch, which arrives with Ctrl, zooms it. A mouse's wheel zooms.
        if (touchpad && !e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control))
        {
            _motion.Drag(sideways ? -turned : 0, sideways ? 0 : turned);
        }
        else if (sideways)
        {
            return;
        }
        else if (touchpad)
        {
            _motion.Pinch(Math.Pow(2, turned / 240.0), point.Position.X, point.Position.Y);
        }
        else
        {
            _motion.Turn(turned / 120.0, point.Position.X, point.Position.Y);
        }

        e.Handled = true;
        ByHand();
    }

    // ---- drawing ----

    private void Redraw()
    {
        _stale = true;
        if (!_framing && IsLoaded)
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
        try
        {
            var passed = Stopwatch.GetElapsedTime(_lastFrame);
            _lastFrame = Stopwatch.GetTimestamp();
            var before = _motion.View;
            var moving = _motion.Advance(passed);
            if (_stale || _motion.View != before)
            {
                _stale = moving;    // one frame more: at rest other pictures are wanted than on the way
                Draw();
            }
            else if (!moving)
            {
                StopFrames();
            }
        }
        catch (Exception ex)
        {
            // What leaves this ends the app. The map stays as it was last drawn, until it is moved again.
            StopFrames();
            WentWrong?.Invoke(ex);
        }
    }

    private void Draw()
    {
        var view = _motion.View;
        if (view.IsEmpty)
        {
            return;
        }

        if (_source is not null)
        {
            DrawPictures(view);
        }

        PlaceWeb(view);
        PlaceMarkers(view);
        Ring.Visibility = _ring is null ? Visibility.Collapsed : Visibility.Visible;
        if (_ring is { } ring)
        {
            var (x, y) = view.ToScreen(ring);
            (RingMove.X, RingMove.Y) = (x - 17, y - 17);
        }

        (ZoomIn.IsEnabled, ZoomOut.IsEnabled) = (view.Zoom < view.MaxZoom, view.Zoom > view.Farthest);
        if (view != _said)
        {
            _said = view;
            Moved?.Invoke(view);
        }
    }

    private void DrawPictures(MapViewport view)
    {
        if (!_levels.TryGetValue(view.Level, out var level))
        {
            _levels[view.Level] = level = new Level(view.Level, view);
            Levels.Children.Add(level.Canvas);
        }

        // The level in use on top, what stands in for it below.
        foreach (var each in _levels.Values)
        {
            Canvas.SetZIndex(each.Canvas, each == level ? 100 : each.Zoom);
            each.Place(view, XamlRoot?.RasterizationScale ?? 1);
        }

        _wanted = view.Tiles(view.Level);
        foreach (var tile in _wanted)
        {
            if (!level.Images.ContainsKey(tile) && Ready(tile.Wrapped) is { } picture)
            {
                level.Add(tile, picture);
            }
        }

        level.Keep(view.Tiles(view.Level, around: 1));

        // Other levels stay until this one covers the view, so that a zoom never shows bare ground it had a picture for.
        var whole = _wanted.TrueForAll(level.Images.ContainsKey);
        foreach (var other in _levels.Values.Where(other => other != level && (whole || Math.Abs(other.Zoom - level.Zoom) > 4)).ToArray())
        {
            Levels.Children.Remove(other.Canvas);
            _levels.Remove(other.Zoom);
        }

        if (whole != _whole)
        {
            _whole = whole;
            if (whole)
            {
                Covered?.Invoke();
            }
        }

        // What is no longer in view is not waited for: the engine then does not ask the map's server for it.
        var wanted = _wanted.Select(tile => tile.Wrapped).ToHashSet();
        Leave(tile => !wanted.Contains(tile));
        if (_motion.WantsPictures)
        {
            Fetch();
        }
    }

    private void Fetch()
    {
        if (_source is not { } source)
        {
            return;
        }

        foreach (var tile in _line.Take(_wanted, tile => _pictures.ContainsKey(tile)))
        {
            var waiting = _coming[tile] = new CancellationTokenSource();
            _ = FetchAsync(source, tile, waiting);
        }

        if (_line.NextTry(_wanted) is { } pause)
        {
            _again.Interval = pause + TimeSpan.FromMilliseconds(50);
            _again.Start();
        }
    }

    // Nobody awaits this: whatever happens, the tile is given back to the line.
    private async Task FetchAsync(Func<MapTile, CancellationToken, Task<byte[]?>> source, MapTile tile, CancellationTokenSource waiting)
    {
        BitmapImage? picture = null;
        try
        {
            if (await source(tile, waiting.Token) is { } bytes)
            {
                picture = new BitmapImage();
                using var stream = new MemoryStream(bytes);
                await picture.SetSourceAsync(stream.AsRandomAccessStream());
            }
        }
        catch (OperationCanceledException) when (waiting.IsCancellationRequested)
        {
            // Out of view by now.
        }
        catch (Exception ex)
        {
            picture = null;
            if (!Retries.IsPassing(ex) && ex is not System.Runtime.InteropServices.COMException)      // one is a picture Windows cannot read
            {
                WentWrong?.Invoke(ex);
            }
        }

        if (waiting.IsCancellationRequested)
        {
            return;     // Leave has given it back, and another of the same may be on its way
        }

        _coming.Remove(tile);
        waiting.Dispose();
        if (picture is null)
        {
            _line.Failed(tile);
        }
        else
        {
            _line.Came(tile);
            Keep(tile, picture);
        }

        PictureCame?.Invoke(picture is not null);
        Redraw();
    }

    private void Leave(Func<MapTile, bool> which)
    {
        foreach (var tile in _coming.Keys.Where(which).ToArray())
        {
            _coming.Remove(tile, out var waiting);
            _line.LeftOut(tile);
            waiting!.Cancel();
            waiting.Dispose();
        }
    }

    private BitmapImage? Ready(MapTile tile)
    {
        if (!_pictures.TryGetValue(tile, out var node))
        {
            return null;
        }

        _recent.Remove(node);
        _recent.AddFirst(node);
        return node.Value.Picture;
    }

    private void Keep(MapTile tile, BitmapImage picture)
    {
        _pictures[tile] = _recent.AddFirst((tile, picture));
        if (_recent.Count > Math.Max(KeptPictures, _wanted.Count))
        {
            _pictures.Remove(_recent.Last!.Value.Tile);
            _recent.RemoveLast();
        }
    }

    private void PlaceWeb(MapViewport view)
    {
        if (WebOf is not null && !MapWeb.Stays(view, _webAt, _webZoom))
        {
            CloseWeb();
        }

        if (WebOf is null)
        {
            return;
        }

        var passed = _animates ? Math.Min(1, Stopwatch.GetElapsedTime(_webOpened).TotalSeconds / 0.22) : 1;
        var far = 1 - Math.Pow(1 - passed, 3);
        _stale |= passed < 1;
        var (x, y) = view.ToScreen(_webAt);
        foreach (var (photo, thread, dx, dy) in _web)
        {
            photo.PutAt(x + (dx * far), y + (dy * far));
            (thread.X1, thread.Y1, thread.X2, thread.Y2) = (x, y, x + (dx * far), y + (dy * far));
        }
    }

    /// <summary>
    /// A button for each marker in view and for no other: what cannot be seen must not be tabbed
    /// to or read out. New ones come a few a frame, the largest first.
    /// </summary>
    private void PlaceMarkers(MapViewport view)
    {
        if (_backend is not { } backend)
        {
            return;
        }

        var made = 0;
        var inView = new HashSet<(string, int)>();
        foreach (var (group, at) in _groups)
        {
            foreach (var turn in view.Turns(at, room: 36))
            {
                var key = (group.Id, turn);
                if (!_markers.TryGetValue(key, out var marker))
                {
                    if (made == MadeAFrame)
                    {
                        _stale = true;      // the rest in the next frame
                        continue;
                    }

                    made++;
                    if (!_spare.TryPop(out marker))
                    {
                        marker = new MapMarker();
                        marker.Click += OnMarker;
                        Markers.Children.Add(marker);
                    }

                    marker.Visibility = Visibility.Visible;
                    _markers[key] = marker;
                }

                inView.Add(key);
                marker.Show(backend, group, turn);
                marker.Opacity = _dims && WebOf is { } open && (open.Id != group.Id || turn != _chosenTurn) ? 0.35 : 1;
                var (x, y) = view.ToScreen(at with { X = at.X + turn });
                marker.PutAt(x, y);
            }
        }

        foreach (var key in _markers.Keys.Where(key => !inView.Contains(key)).ToArray())
        {
            PutAway(key);
        }
    }

    private void OnMarker(object sender, RoutedEventArgs e)
    {
        if (sender is MapMarker { Group: { } group } marker)
        {
            _chosenTurn = marker.Turn;
            Chosen?.Invoke(group);
        }
    }

    private void PutAway((string Id, int Turn) key)
    {
        _markers.Remove(key, out var marker);
        if (marker!.FocusState != FocusState.Unfocused)
        {
            Focus(FocusState.Programmatic);     // or the keyboard would be left nowhere
        }

        marker.Clear();
        marker.Visibility = Visibility.Collapsed;
        _spare.Push(marker);
    }

    /// <summary>The pictures of one zoom.</summary>
    private sealed class Level
    {
        private readonly int _originX;
        private readonly int _originY;
        private readonly CompositeTransform _transform = new();
        private double _side = MapViewport.TileSize;

        public Level(int zoom, MapViewport view)
        {
            Zoom = zoom;
            // Counted from near the view: at zoom 19 the world is 134 million units across, more than a float holds.
            (_originX, _originY) = ((int)Math.Floor(view.Center.X * (1 << zoom)), (int)Math.Floor(view.Center.Y * (1 << zoom)));
            Canvas = new Canvas { RenderTransform = _transform };
        }

        public int Zoom { get; }

        public Canvas Canvas { get; }

        public Dictionary<MapTile, Image> Images { get; } = [];

        public void Add(MapTile tile, BitmapImage picture)
        {
            var image = new Image { Source = picture, Width = _side, Height = _side, Stretch = Stretch.Fill };
            Canvas.SetLeft(image, (tile.X - _originX) * MapViewport.TileSize);
            Canvas.SetTop(image, (tile.Y - _originY) * MapViewport.TileSize);
            Images[tile] = image;
            Canvas.Children.Add(image);
        }

        public void Keep(List<MapTile> tiles)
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

        public void Place(MapViewport view, double pixels)
        {
            var across = (double)(1 << Zoom);
            var scale = view.WorldSize / (MapViewport.TileSize * across);
            var atRest = Math.Abs(scale - 1) < 1e-6;
            var (x, y) = view.ToScreen(new(_originX / across, _originY / across));
            if (atRest)
            {
                // On whole pixels: the text in the pictures is sharp only there.
                (x, y) = (Math.Round(x * pixels) / pixels, Math.Round(y * pixels) / pixels);
            }

            // At a zoom in between each picture reaches a little under the next, or the ground shows as a line between them.
            var side = atRest ? MapViewport.TileSize : MapViewport.TileSize + 1.0;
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

    private sealed partial class PhotoMapPeer(PhotoMap owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Pane;

        protected override string GetClassNameCore() => nameof(PhotoMap);

        protected override string GetLocalizedControlTypeCore() => "map";

        protected override bool IsControlElementCore() => true;

        protected override bool IsContentElementCore() => true;
    }
}
