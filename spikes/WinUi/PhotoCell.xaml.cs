using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace NeonSift.WinUiTrial;

/// <summary>What one place in the grid draws. The grid reuses these, so a cell shows many photos in its life.</summary>
public sealed partial class PhotoCell : UserControl
{
    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(
        nameof(Item), typeof(PhotoItem), typeof(PhotoCell), new PropertyMetadata(null, (d, e) => ((PhotoCell)d).Show(e.OldValue as PhotoItem, e.NewValue as PhotoItem)));

    /// <summary>The cells on the page, for the measurements.</summary>
    internal static HashSet<PhotoCell> Live { get; } = [];

    private CancellationTokenSource? _loading;

    public PhotoCell()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            Live.Add(this);
            SayName();
        };
        Unloaded += (_, _) =>
        {
            Live.Remove(this);
            _loading?.Cancel();
        };
    }

    public PhotoItem? Item
    {
        get => (PhotoItem?)GetValue(ItemProperty);
        set => SetValue(ItemProperty, value);
    }

    /// <summary>Whether the photo it stands for is drawn, or has nothing to draw.</summary>
    internal bool IsDrawn => Item?.Asset is { } asset && (asset.ThumbnailKey is null || Picture.Source is not null);

    private void Show(PhotoItem? old, PhotoItem? item)
    {
        if (old is not null)
        {
            old.PropertyChanged -= OnFilled;
        }

        Picture.Source = null;
        MonthTag.Visibility = Visibility.Collapsed;
        _loading?.Cancel();
        if (item is null)
        {
            return;
        }

        if (item.Asset is null)
        {
            item.PropertyChanged += OnFilled;
            _ = item.List.NeedAsync(item.Index);
            return;
        }

        Fill(item);
    }

    // The container is what a screen reader stops at. It is not there yet when the first photo is given.
    private void SayName()
    {
        if (Item?.Asset is { } asset && VisualTreeHelper.GetParent(this) is { } parent)
        {
            var container = parent;
            while (container is not null and not ItemContainer)
            {
                container = VisualTreeHelper.GetParent(container);
            }

            AutomationProperties.SetName(container ?? this, asset.CapturedAt is { } taken
                ? $"{asset.FileName}, taken {taken.ToString("d MMMM yyyy", CultureInfo.CurrentCulture)}"
                : asset.FileName);
        }
    }

    private void OnFilled(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is PhotoItem item && item == Item)
        {
            item.PropertyChanged -= OnFilled;
            Fill(item);
        }
    }

    private async void Fill(PhotoItem item)
    {
        var asset = item.Asset!;
        MonthText.Text = item.Month ?? "";
        MonthTag.Visibility = item.Month is null ? Visibility.Collapsed : Visibility.Visible;
        SayName();

        if (asset.ThumbnailKey is not { } key)
        {
            return;
        }

        if (Pictures.Ready(key) is { } ready)
        {
            Picture.Source = ready;
            return;
        }

        var loading = _loading = CancellationTokenSource.CreateLinkedTokenSource(Trial.Closing);
        try
        {
            for (var failures = 1; ; failures++)
            {
                try
                {
                    var picture = await Pictures.LoadAsync(key, keep: true, loading.Token);
                    if (!loading.IsCancellationRequested)
                    {
                        Picture.Source = picture;
                    }

                    return;
                }
                catch (Exception ex) when (Trial.IsPassing(ex))
                {
                    Trial.Note($"picture {key}, failure {failures}: {ex.Message}");
                }

                // For as long as this cell shows this photo.
                await Task.Delay(Trial.PauseAfter(failures), loading.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // Scrolled past, or the window is closing.
        }
        catch (Exception ex)
        {
            Trial.Note($"picture {key}: {ex}");       // not a picture; trying again would not help
        }
    }
}
