using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NeonSift.Contracts;
using NeonSift.Presentation;
using NeonSift.WindowsApp.Services;

namespace NeonSift.WindowsApp;

/// <summary>
/// The button on the map for a photo or a group. The map reuses these, so one stands for many in its life.
/// What it stands for is in fields of its own: compiled ahead of time, an object read back from XAML (a Tag,
/// a RenderTransform) may not cast to what it is, and no warning says so.
/// </summary>
public sealed partial class MapMarker : Button
{
    private readonly PicturePlace _picture;
    private string? _key;

    public MapMarker()
    {
        InitializeComponent();
        _picture = new PicturePlace(picture =>
        {
            Photo.ImageSource = picture;
            Blank.Visibility = picture is null ? Visibility.Visible : Visibility.Collapsed;
        });

        // A tap on the map closes what is open on it, and two zoom; on a marker it is a click.
        Tapped += (_, e) => e.Handled = true;
        DoubleTapped += (_, e) => e.Handled = true;
    }

    internal MapGroup? Group { get; private set; }

    /// <summary>The photo, for one of a group that is spread out.</summary>
    internal AssetInfo? Asset { get; private set; }

    /// <summary>Which copy of the world it is on, where the map shows it more than once.</summary>
    internal int Turn { get; private set; }

    internal void Show(Backend backend, MapGroup group, int turn)
    {
        Turn = turn;
        if (Group == group)
        {
            return;
        }

        (Group, Asset) = (group, null);
        Number.Text = MapText.Short(group.Count);
        Under.Visibility = Badge.Visibility = group.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        Named(MapText.Marker(group));
        Draw(backend, group.CoverKey);
    }

    /// <summary>One photo of a group that is spread out.</summary>
    internal void Show(Backend backend, AssetInfo? asset)
    {
        if (asset is null || asset == Asset)
        {
            return;
        }

        (Group, Asset) = (null, asset);
        Under.Visibility = Badge.Visibility = Visibility.Collapsed;
        Named(PhotoText.Label(asset));
        Draw(backend, asset.ThumbnailKey);
    }

    /// <summary>The stack in a web, for the photos there is no place for.</summary>
    /// <param name="asset">The first of them.</param>
    internal void ShowMore(Backend backend, AssetInfo? asset, int more, int all)
    {
        (Group, Asset) = (null, asset);
        Number.Text = MapText.More(more);
        Under.Visibility = Badge.Visibility = Visibility.Visible;
        Named(MapText.MoreAloud(more, all));
        Draw(backend, asset?.ThumbnailKey);
    }

    /// <summary>It stands for nothing now: a picture on its way for it is not waited for.</summary>
    internal void Clear()
    {
        (Group, Asset, _key) = (null, null, null);
        _picture.Clear();
    }

    /// <summary>Puts its middle there.</summary>
    internal void PutAt(double x, double y) => (Move.X, Move.Y) = (x - (MapWeb.PhotoSide / 2), y - (MapWeb.PhotoSide / 2));

    private void Named(string name)
    {
        AutomationProperties.SetName(this, name);
        ToolTipService.SetToolTip(this, name);
    }

    private void Draw(Backend backend, string? key)
    {
        if (key is null || key != _key)
        {
            _key = key;
            _picture.Show(backend, key, (int)Math.Ceiling(MapWeb.PhotoSide * (XamlRoot?.RasterizationScale ?? 1) / 16) * 16);
        }
    }
}
