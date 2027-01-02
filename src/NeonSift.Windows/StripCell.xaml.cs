using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NeonSift.Presentation;
using NeonSift.WindowsApp.Services;

namespace NeonSift.WindowsApp;

/// <summary>What one place in the strip draws. The strip reuses these, so a cell shows many photos in its life.</summary>
public sealed partial class StripCell : UserControl
{
    private readonly PicturePlace _picture;
    private MapStrip? _strip;
    private PhotoSlot? _slot;
    private string? _name;

    public StripCell()
    {
        InitializeComponent();
        _picture = new PicturePlace(picture => Picture.Source = picture);

        // The list gives each cell its photo as its data context.
        DataContextChanged += (_, e) => Show(e.NewValue as PhotoSlot);
        Loaded += (_, _) =>
        {
            for (var at = VisualTreeHelper.GetParent(this); at is not null && _strip is null; at = VisualTreeHelper.GetParent(at))
            {
                _strip = at as MapStrip;
            }

            (Container, _name) = (Found(), null);
            _strip?.Entered(this);
            Show(DataContext as PhotoSlot);
        };
        Unloaded += (_, _) =>
        {
            Show(null);
            _strip?.Left(this);
            (_strip, Container) = (null, null);
        };
    }

    internal PhotoSlot? Slot => _slot;

    /// <summary>What a screen reader stops at, and what takes the keyboard. Found once, when the cell comes on screen.</summary>
    internal ListViewItem? Container { get; private set; }

    private ListViewItem? Found()
    {
        var at = VisualTreeHelper.GetParent(this);
        while (at is not null and not ListViewItem)
        {
            at = VisualTreeHelper.GetParent(at);
        }

        return at as ListViewItem;
    }

    internal void ShowChoice() => Ring.Visibility = _slot is not null && _slot == _strip?.Chosen ? Visibility.Visible : Visibility.Collapsed;

    private void Show(PhotoSlot? slot)
    {
        if (_slot is not null)
        {
            _slot.Changed -= Fill;
        }

        _slot = _strip is null ? null : slot;
        if (_slot is null)
        {
            _picture.Clear();
            return;
        }

        // For as long as it is on screen: the photo arrives with its page, and may be another one after the library changed.
        _slot.Changed += Fill;
        Fill();
        if (_slot.Asset is null)
        {
            _ = _slot.Pages.NeedAsync(_slot.Index);
        }
    }

    private void Fill()
    {
        if (_strip?.Backend is not { } backend || _slot is not { } slot)
        {
            return;
        }

        var asset = slot.Asset;
        Blank.Text = asset is { ThumbnailKey: null } ? asset.FileName : "";
        var mark = asset is null ? null : PhotoText.Mark(asset);
        MarkText.Text = mark?.Text ?? "";
        MarkTag.Visibility = mark is null ? Visibility.Collapsed : Visibility.Visible;
        ToolTipService.SetToolTip(Frame, asset is null ? null : PhotoText.Tip(asset, mark?.Explanation ?? asset.FileName));
        var name = asset is null ? PhotoText.Loading : PhotoText.Label(asset);
        if (name != _name && Container is { } container)
        {
            AutomationProperties.SetName(container, _name = name);
        }

        ShowChoice();
        _picture.Show(backend, asset?.ThumbnailKey, (int)Math.Ceiling(Width * (XamlRoot?.RasterizationScale ?? 1) / 16) * 16);
    }
}
