using System.Globalization;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;

namespace MapSpike.App;

public sealed partial class MainWindow : Window
{
    private const int StripHolds = 500;
    private static readonly string[] s_args = Environment.GetCommandLineArgs();
    private readonly HttpClient _http = new() { BaseAddress = new(Argument("--server") ?? "http://127.0.0.1:7399"), Timeout = TimeSpan.FromSeconds(20) };
    private readonly DispatcherQueueTimer _settled;
    private Cluster? _open;
    private int _strips;
    private long? _detailed;

    public MainWindow()
    {
        InitializeComponent();
        var scale = GetDpiForWindow(Win32Interop.GetWindowFromWindowId(AppWindow.Id)) / 96.0;
        AppWindow.Resize(new((int)(1280 * scale), (int)(840 * scale)));
        Map.TileSource = tile => BytesAsync($"map/tiles/{tile.Zoom}/{tile.X}/{tile.Y}");
        Map.ThumbSource = id => BytesAsync($"map/thumbs/{id}");
        Map.ClusterSource = (west, north, east, south, zoom) =>
        {
            var (nw, se) = (new WorldPoint(west, north), new WorldPoint(east, south));
            return _http.GetFromJsonAsync($"map/clusters?{Stretch(nw.Longitude, nw.Latitude, se.Longitude, se.Latitude)}&zoom={zoom}&perTile={Map.PerTile}", AppJson.Default.ClusterPage);
        };
        _settled = DispatcherQueue.CreateTimer();
        (_settled.Interval, _settled.IsRepeating) = (TimeSpan.FromMilliseconds(250), false);
        _settled.Tick += (_, _) => FollowNow();
        Map.Moved += () =>
        {
            Status.Text = string.Create(CultureInfo.CurrentCulture, $"Zoom {Map.View.Zoom:F2} at {Map.View.Center.Latitude:F4}, {Map.View.Center.Longitude:F4} · {Map.MarkersShown} markers");
            if (FollowSwitch.IsOn)
            {
                _settled.Start();       // again with each move, so it fires once the map rests
            }
        };
        Map.Opened += OnOpened;
        Map.MoreWanted += async cluster => await ShowStripAsync(cluster);
        Map.PhotoOpened += OpenPhoto;
        if (Argument("--measure") is { } to)
        {
            Map.Look(Argument("--markers") != "numbers");
            Map.Loaded += async (_, _) =>
            {
                await new Measure(Map).RunAsync(to);
                Close();
            };
        }
    }

    public static string? Argument(string name) => Array.IndexOf(s_args, name) is >= 0 and var at && at + 1 < s_args.Length ? s_args[at + 1] : null;

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint window);

    private static string Stretch(double west, double north, double east, double south) =>
        string.Create(CultureInfo.InvariantCulture, $"west={west:R}&north={north:R}&east={east:R}&south={south:R}");

    private async Task<byte[]?> BytesAsync(string address)
    {
        using var answer = await _http.GetAsync(address);
        return answer.IsSuccessStatusCode ? await answer.Content.ReadAsByteArrayAsync() : null;
    }

    private async Task<PhotoPage?> PhotosAsync(string which, int take)
    {
        try
        {
            return await _http.GetFromJsonAsync($"map/{which}&take={take}", AppJson.Default.PhotoPage);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Status.Text = "The photos here cannot be listed right now.";
            return null;
        }
    }

    private async void OnOpened(Cluster cluster)
    {
        switch (OpenBox.SelectedIndex)
        {
            case 0:
                await ShowStripAsync(cluster);
                break;
            case 1 when await PhotosAsync($"group?cells={cluster.Cells}", 22) is { } page:
                Map.Spread(cluster, page);
                Map.FocusWeb();
                break;
            case 2:
                Map.Show(cluster);
                break;
        }
    }

    private async Task ShowStripAsync(Cluster cluster)
    {
        FollowSwitch.IsOn = false;
        _open = cluster;
        CloserButton.Visibility = Visibility.Visible;
        await FillStripAsync($"group?cells={cluster.Cells}", "in this group");
    }

    private async void FollowNow()
    {
        var view = Map.View;
        var (nw, se) = (new WorldPoint(view.West, Math.Max(0, view.North)), new WorldPoint(Math.Min(view.East, view.West + 1), Math.Min(1, view.South)));
        CloserButton.Visibility = Visibility.Collapsed;
        await FillStripAsync($"photos?{Stretch(nw.Longitude, nw.Latitude, se.Longitude, se.Latitude)}", "in view");
    }

    private async Task FillStripAsync(string which, string where)
    {
        var mine = ++_strips;
        if (await PhotosAsync(which, StripHolds) is not { } page || mine != _strips)
        {
            return;
        }

        List<PhotoItem> items = [.. page.Photos.Select(photo => new PhotoItem(photo))];
        StripList.ItemsSource = items;
        StripTitle.Text = string.Create(CultureInfo.CurrentCulture, $"{page.Total:N0} photos {where}{(page.Total > StripHolds ? $", the first {StripHolds} here" : "")}");
        Strip.Visibility = Visibility.Visible;
    }

    private async void OpenPhoto(PhotoPlace photo)
    {
        DetailsTitle.Text = $"Photo {photo.Id}\n{MarkerButton.Place(photo.Latitude, photo.Longitude)}";
        DetailsPicture.Source = null;
        _detailed = photo.Id;
        Details.Visibility = Visibility.Visible;
        BackButton.Focus(FocusState.Programmatic);
        if (await Map.ThumbSource!(photo.Id) is { } bytes)
        {
            var picture = new BitmapImage();
            using var stream = new MemoryStream(bytes);
            await picture.SetSourceAsync(stream.AsRandomAccessStream());
            DetailsPicture.Source = picture;
        }
    }

    private async void OnStripContent(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is PhotoItem item)
        {
            await item.LoadAsync(Map);
        }
    }

    private void OnStripSelected(object sender, SelectionChangedEventArgs e) => Map.Point((StripList.SelectedItem as PhotoItem)?.Place);

    private void OnStripClick(object sender, ItemClickEventArgs e)
    {
        // The first click points it out on the map, a second opens it.
        if (e.ClickedItem is PhotoItem item && ReferenceEquals(StripList.SelectedItem, item))
        {
            OpenPhoto(item.Place);
        }
    }

    private void OnBack(object sender, RoutedEventArgs e) => Back();

    private void Back()
    {
        Details.Visibility = Visibility.Collapsed;
        if (Map.WebOpen)
        {
            Map.FocusWeb(_detailed);
        }
        else
        {
            Map.Focus(FocusState.Programmatic);
        }
    }

    private void OnDetailsKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            Back();
            e.Handled = true;
        }
    }

    private void OnLook(object sender, SelectionChangedEventArgs e) => Map?.Look(LookBox.SelectedIndex == 0);

    private void OnHow(object sender, SelectionChangedEventArgs e) => Map?.CloseWeb();

    private void OnFollow(object sender, RoutedEventArgs e)
    {
        if (FollowSwitch.IsOn)
        {
            FollowNow();
        }
    }

    private void OnCloser(object sender, RoutedEventArgs e) => Map.Show(_open!);

    private void OnCloseStrip(object sender, RoutedEventArgs e)
    {
        _strips++;
        FollowSwitch.IsOn = false;
        Strip.Visibility = Visibility.Collapsed;
        StripList.ItemsSource = null;
        Map.Point(null);
    }
}

[JsonSerializable(typeof(ClusterPage))]
[JsonSerializable(typeof(PhotoPage))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal sealed partial class AppJson : JsonSerializerContext;
