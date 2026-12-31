using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using NeonSift.Presentation;

namespace NeonSift.WindowsApp;

/// <summary>What the grid's cells need of the screen they are on.</summary>
internal interface IPhotoGrid
{
    Services.Backend Backend { get; }

    PhotoSelection Selection { get; }

    void Entered(PhotoCell cell);

    void Left(PhotoCell cell);

    /// <summary>The tick on a photo was clicked or touched.</summary>
    void Ticked(int index);

    /// <summary>Whether the search on screen found this photo by a name, and not by what is in the picture.</summary>
    bool FoundByName(long assetId);
}

/// <summary>What one place in the grid draws. The grid reuses these, so a cell shows many photos in its life.</summary>
public sealed partial class PhotoCell : UserControl
{
    private IPhotoGrid? _grid;
    private PhotoSlot? _slot;
    private CancellationTokenSource? _loading;
    private bool _over;

    public PhotoCell()
    {
        InitializeComponent();

        // The grid gives each cell its photo as its data context.
        DataContextChanged += (_, e) => Show(e.NewValue as PhotoSlot);
        Loaded += (_, _) =>
        {
            for (var at = VisualTreeHelper.GetParent(this); at is not null && _grid is null; at = VisualTreeHelper.GetParent(at))
            {
                _grid = at as IPhotoGrid;
            }

            _grid?.Entered(this);
            Show(DataContext as PhotoSlot);
        };
        Unloaded += (_, _) =>
        {
            Show(null);
            _grid?.Left(this);
            _grid = null;
        };
    }

    /// <summary>The place it shows now.</summary>
    internal PhotoSlot? Slot => _slot;

    /// <summary>Whether the photo it stands for is drawn, or has nothing to draw. For measuring.</summary>
    internal bool IsDrawn => _slot?.Asset is { } asset && (asset.ThumbnailKey is null || Picture.Source is not null);

    /// <summary>What a screen reader stops at, and what takes the keyboard.</summary>
    internal ItemContainer? Container
    {
        get
        {
            var at = VisualTreeHelper.GetParent(this);
            while (at is not null and not ItemContainer)
            {
                at = VisualTreeHelper.GetParent(at);
            }

            return at as ItemContainer;
        }
    }

    private void Show(PhotoSlot? slot)
    {
        if (_slot is not null)
        {
            _slot.Changed -= Fill;
        }

        _loading?.Cancel();
        _loading = null;
        _slot = _grid is null ? null : slot;
        if (_slot is null)
        {
            Picture.Source = null;
            return;
        }

        // For as long as it is on screen: the photo arrives with its page, and may be
        // another one after the library changed.
        _slot.Changed += Fill;
        Fill();
        if (_slot.Asset is null)
        {
            _ = _slot.Pages.NeedAsync(_slot.Index);
        }
    }

    /// <summary>Draws whether it is selected. Called for every cell on screen when the selection changes.</summary>
    internal void ShowChoice()
    {
        if (_grid is not { } grid || _slot is not { } slot)
        {
            return;
        }

        var selected = slot.Index < slot.Pages.Count && grid.Selection.IsSelected(slot.Asset);      // the photo, not the place: another one may be here now
        VisualStateManager.GoToState(this, selected ? "Chosen" : _over || grid.Selection.Count > 0 ? "Offered" : "Plain", useTransitions: false);
        SayName(selected);
    }

    private void SayName(bool selected)
    {
        if (_slot?.Asset is { } asset && Container is { } container)
        {
            var label = PhotoText.Label(asset, _grid?.FoundByName(asset.AssetId) == true);
            AutomationProperties.SetName(container, selected ? $"{label}, selected" : label);
        }
    }

    private void Fill()
    {
        _loading?.Cancel();
        _loading = null;
        if (_grid is not { } grid || _slot is not { } slot)
        {
            return;
        }

        var asset = slot.Asset;
        MonthText.Text = slot.Month ?? "";
        MonthTag.Visibility = slot.Month is null ? Visibility.Collapsed : Visibility.Visible;

        // What is wrong with it comes first; otherwise, that a search found it by a name. Then
        // the name is what the person wants to see, and the tooltip gives it with the reason.
        var named = asset is not null && grid.FoundByName(asset.AssetId);
        var mark = asset is null ? null : PhotoText.Mark(asset) ?? (named ? SearchText.FoundByName : null);
        MarkText.Text = mark?.Text ?? "";
        var pair = asset is null ? null : PhotoText.Pair(asset);
        PairText.Text = pair ?? "";
        PairTag.Visibility = pair is null ? Visibility.Collapsed : Visibility.Visible;
        var tip = mark == SearchText.FoundByName ? $"{asset!.FileName}\n{mark.Explanation}" : mark?.Explanation ?? asset?.FileName;
        ToolTipService.SetToolTip(Frame, pair is null ? tip : $"{tip}\n{PhotoText.PairExplanation(asset!)}");
        VisualStateManager.GoToState(this, mark?.Kind switch
        {
            null => "NoMark",
            "offline" => "Offline",
            "missing" => "Missing",
            _ => "Quiet",
        }, useTransitions: false);

        // A photo with no preview yet says which file it is.
        Blank.Text = asset is { ThumbnailKey: null } ? asset.FileName : "";
        Blank.Visibility = asset is { ThumbnailKey: null } ? Visibility.Visible : Visibility.Collapsed;
        ShowChoice();

        if (asset?.ThumbnailKey is not { } key)
        {
            Picture.Source = null;
        }
        else if (grid.Backend.Pictures.Ready(key, Side()) is { } ready)
        {
            Picture.Source = ready;
        }
        else
        {
            Picture.Source = null;
            _ = LoadAsync(grid.Backend, key);
        }
    }

    // The side of the cell in pixels of the screen, a little up, so that cells a pixel apart share a picture.
    private int Side()
    {
        var side = Math.Max(176, Math.Max(ActualWidth, ActualHeight)) * (XamlRoot?.RasterizationScale ?? 1);
        return (int)Math.Ceiling(side / 16) * 16;
    }

    private async Task LoadAsync(Services.Backend backend, string key)
    {
        var loading = _loading = CancellationTokenSource.CreateLinkedTokenSource(backend.Closing);
        try
        {
            for (var failures = 1; ; failures++)
            {
                try
                {
                    var picture = await backend.Pictures.LoadAsync(key, Side(), keep: true, loading.Token);
                    if (!loading.IsCancellationRequested)
                    {
                        Picture.Source = picture;
                    }

                    return;
                }
                catch (Exception ex) when (Retries.IsPassing(ex, loading.Token))
                {
                    backend.Note($"A thumbnail could not be fetched (try {failures})", ex);
                }

                // For as long as this cell shows this photo.
                await Task.Delay(Retries.PauseAfter(failures), loading.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // Scrolled past, or the window is closing.
        }
        catch (Exception ex)
        {
            backend.Note("A thumbnail could not be drawn", ex);       // not a picture; trying again would not help
        }
        finally
        {
            loading.Dispose();
            if (_loading == loading)
            {
                _loading = null;
            }
        }
    }

    private void OnOver(object sender, PointerRoutedEventArgs e)
    {
        _over = true;
        ShowChoice();
    }

    private void OnOut(object sender, PointerRoutedEventArgs e)
    {
        _over = false;
        ShowChoice();
    }

    // Handled, so that the click on the tick does not also open the photo.
    private void OnCheckPressed(object sender, PointerRoutedEventArgs e) => e.Handled = true;

    private void OnCheckReleased(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
        if (_slot is { } slot)
        {
            _grid?.Ticked(slot.Index);
        }
    }
}
