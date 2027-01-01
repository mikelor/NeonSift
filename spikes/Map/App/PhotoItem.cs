using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Xaml.Media.Imaging;

namespace MapSpike.App;

/// <summary>One photo in the strip. Its picture is asked for when it comes into view.</summary>
public sealed partial class PhotoItem(PhotoPlace place) : INotifyPropertyChanged
{
    private bool _asked;

    public event PropertyChangedEventHandler? PropertyChanged;

    public PhotoPlace Place { get; } = place;

    public string Name => string.Create(CultureInfo.CurrentCulture, $"Photo {Place.Id} near {MarkerButton.Place(Place.Latitude, Place.Longitude)}");

    public BitmapImage? Picture { get; private set; }

    public async Task LoadAsync(MapView map)
    {
        if (_asked)
        {
            return;
        }

        _asked = true;
        Picture = await map.ThumbAsync(Place.Id);
        _asked = Picture is not null;
        PropertyChanged?.Invoke(this, new(nameof(Picture)));
    }
}
