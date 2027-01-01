using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using NeonSift.Contracts;
using NeonSift.Presentation;
using NeonSift.WindowsApp.Services;
using Windows.System;

namespace NeonSift.WindowsApp;

/// <summary>
/// One photo, large. It is looked up by its place in the list once, when it is opened or
/// stepped to; after that the viewer holds that photo, so a scan adding photos does not change
/// the picture under the person. Only the next step is by place again.
/// </summary>
public sealed partial class PhotoView : UserControl
{
    private readonly Latest _viewing = new();
    private Backend? _backend;
    private PhotoFiles? _files;
    private PhotoList? _list;
    private AssetInfo? _asset;
    private int _index;

    public PhotoView()
    {
        InitializeComponent();
        Near.Content = MapText.Near;
        ToolTipService.SetToolTip(Near, MapText.NearHint);
    }

    /// <summary>Closed, with the place of the photo that was last shown.</summary>
    internal event Action<int>? Closed;

    /// <summary>The person asked for photos that look like the one shown.</summary>
    internal event Action<AssetInfo>? SimilarAsked;

    /// <summary>The person asked for the map around the place the photo shown was taken at. It has one.</summary>
    internal event Action<AssetInfo>? NearAsked;

    /// <summary>The person asked to put the photo shown in an album. What came of it is told with <see cref="SayOf"/>.</summary>
    internal event Action<AssetInfo>? AlbumAsked;

    /// <summary>The person asked for the tags of the photo shown. When they changed, <see cref="TagsChangedAsync"/> shows them anew.</summary>
    internal event Action<AssetInfo>? TagsAsked;

    /// <summary>The tags of a photo changed: its facts are asked for again, if it is still the one shown.</summary>
    internal async Task TagsChangedAsync(AssetInfo about)
    {
        if (_backend is not { } backend || _asset != about)
        {
            return;
        }

        try
        {
            if (await backend.Client.GetAssetAsync(about.AssetId, backend.Closing) is { } detail && _asset == about)
            {
                ShowFacts(about, detail);
            }
        }
        catch (OperationCanceledException)
        {
            // The window is closing.
        }
        catch (Exception ex) when (Retries.IsPassing(ex))
        {
            backend.Note("A photo's tags could not be shown anew", ex);       // they are right the next time the photo is opened
        }
        catch (Exception ex)
        {
            backend.Report("A photo's tags could not be shown anew", ex);
        }
    }

    /// <summary>Says something about the photo shown, under its buttons: nothing when another photo is shown by now.</summary>
    internal void SayOf(AssetInfo about, string said)
    {
        if (_asset == about)
        {
            Live.Say(Said, said);
        }
    }

    internal bool IsOpen => Visibility == Visibility.Visible;

    /// <summary>The photo shown now, once it is known.</summary>
    internal AssetInfo? Shown => _asset;

    /// <summary>The photo that was shown when this was closed: its place in the list may be another's by now.</summary>
    internal long? LastShown { get; private set; }

    internal void Open(Backend backend, PhotoFiles files, PhotoList list, int index)
    {
        (_backend, _files, _list, _index) = (backend, files, list, index);
        Visibility = Visibility.Visible;
        Zoom.Focus(FocusState.Programmatic);
        _ = LoadAsync();
    }

    internal void Close()
    {
        if (!IsOpen)
        {
            return;
        }

        _viewing.End();
        Visibility = Visibility.Collapsed;
        Large.Source = null;
        LastShown = _asset?.AssetId;
        _asset = null;
        Closed?.Invoke(_index);
    }

    private async Task LoadAsync()
    {
        if (_backend is not { } backend || _list is not { } list)
        {
            return;
        }

        var turn = _viewing.Begin(backend.Closing);
        var index = _index;
        _asset = null;
        Similar.Visibility = Visibility.Collapsed;      // until the photo is known to be one that can be compared
        Large.Source = null;
        Zoom.ChangeView(0, 0, 1, disableAnimation: true);
        FileName.Text = "";
        Said.Text = "";
        Facts.Children.Clear();
        Files.Children.Clear();
        Files.Visibility = Visibility.Collapsed;
        Reveal.Visibility = Visibility.Visible;
        VisualStateManager.GoToState(this, "NoNotice", useTransitions: false);
        ShowPosition();
        Act(false);
        Near.Visibility = Visibility.Collapsed;
        AddToAlbum.IsEnabled = EditTags.IsEnabled = false;      // of which photo is not known yet: pressed now they would do nothing, and say nothing
        Say("Opening…", null);

        var slot = list.Pages.At(index);
        static void Waiting()
        {
            // Listening is what keeps its page being tried again.
        }

        slot.Changed += Waiting;
        try
        {
            while (slot.Asset is null && turn.IsLatest && !turn.Token.IsCancellationRequested && index < list.Count)
            {
                // Waiting ends with the turn, so that this stops listening at once, and a page
                // that keeps failing is no longer tried again on the viewer's account. The
                // fetch itself goes on for whoever else waits for it.
                await list.Pages.NeedAsync(index).WaitAsync(turn.Token);
            }

            if (!turn.IsLatest)
            {
                return;
            }

            if (slot.Asset is not { } asset || index >= list.Count)
            {
                Say("This photo is no longer in the catalog.", null);
                return;
            }

            _asset = asset;
            AddToAlbum.IsEnabled = EditTags.IsEnabled = true;
            Near.Visibility = asset is { Latitude: not null, Longitude: not null } ? Visibility.Visible : Visibility.Collapsed;
            Similar.Visibility = PhotoText.CanBeCompared(asset) ? Visibility.Visible : Visibility.Collapsed;
            FileName.Text = asset.FileName;
            ShowFacts(asset, null);
            Act(asset is { IsMissing: false, IsVolumeOnline: true });

            // The small picture at once, when the grid has it, until the large one is here.
            Large.Source = asset.ThumbnailKey is { } small ? backend.Pictures.Ready(small) : null;
            if (asset.PreviewKey is null)
            {
                Say("No preview for this photo", PhotoText.Mark(asset)?.Explanation);
            }
            else if (Large.Source is not null)
            {
                Say(null, null);
            }

            var detail = PersistAsync(token => backend.Client.GetAssetAsync(asset.AssetId, token), turn, "A photo's details could not be fetched");
            if (asset.PreviewKey is { } key)
            {
                var picture = await PersistAsync(token => backend.Pictures.LoadAsync(key, side: 0, keep: false, token), turn, "A preview could not be fetched");
                if (turn.IsLatest)
                {
                    Large.Source = picture;
                    Say(null, null);
                }
            }

            if (await detail is { } about && turn.IsLatest)
            {
                ShowFacts(asset, about);
            }
        }
        catch (OperationCanceledException)
        {
            // Another photo was opened, the viewer was closed, or the window is closing.
        }
        catch (Exception ex)
        {
            backend.Report("A photo could not be shown", ex);
            if (turn.IsLatest)
            {
                Say("This photo could not be shown", Backend.SeeLog, again: true);
            }
        }
        finally
        {
            slot.Changed -= Waiting;
        }
    }

    /// <summary>Asks until there is an answer, for as long as this photo is the one shown.</summary>
    private async Task<T> PersistAsync<T>(Func<CancellationToken, Task<T>> ask, Latest.Turn turn, string what)
    {
        for (var failures = 1; ; failures++)
        {
            try
            {
                return await ask(turn.Token);
            }
            catch (Exception ex) when (Retries.IsPassing(ex, turn.Token))
            {
                _backend?.Note($"{what} (try {failures})", ex);
                if (turn.IsLatest && Large.Source is null)
                {
                    Say("The engine is not answering", "It is being tried again.", again: true);
                }
            }

            await Task.Delay(Retries.PauseAfter(failures), turn.Token);
        }
    }

    private void Say(string? heading, string? text, bool again = false)
    {
        Note.Visibility = heading is null ? Visibility.Collapsed : Visibility.Visible;
        NoteHeading.Text = heading ?? "";
        NoteText.Text = text ?? "";
        NoteText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        Again.Visibility = again ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowPosition()
    {
        var count = _list?.Count ?? 0;
        Position.Text = string.Create(CultureInfo.CurrentCulture, $"{_index + 1:N0} of {count:N0}");
        Previous.Visibility = _index > 0 ? Visibility.Visible : Visibility.Collapsed;
        Next.Visibility = _index < count - 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowFacts(AssetInfo asset, AssetDetail? detail)
    {
        var notice = PhotoText.Notice(asset, detail);
        Notice.Text = notice ?? "";
        VisualStateManager.GoToState(this, notice is null ? "NoNotice" : asset.IsMissing ? "Gone" : "Away", useTransitions: false);

        Facts.Children.Clear();
        Facts.RowDefinitions.Clear();
        foreach (var (name, value) in PhotoText.Facts(asset, detail))
        {
            var row = Facts.RowDefinitions.Count;
            Facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Fainter, not another color: what it inherits follows high contrast by itself.
            var label = new TextBlock { Text = name, Opacity = 0.65 };
            var fact = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(fact, $"{name}: {value}");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(label, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            Grid.SetRow(label, row);
            Grid.SetRow(fact, row);
            Grid.SetColumn(fact, 1);
            Facts.Children.Add(label);
            Facts.Children.Add(fact);
        }

        ShowFiles(asset, detail);
    }

    /// <summary>
    /// A RAW and its JPEG: both files by name, each with its kind and size and its own Show in
    /// Explorer, which then takes the place of the one button a single file has.
    /// </summary>
    private void ShowFiles(AssetInfo asset, AssetDetail? detail)
    {
        var files = PhotoText.Files(asset, detail);
        var hadKeyboard = Files.Children.OfType<FrameworkElement>().SelectMany(row => ((Panel)row).Children.OfType<Button>())
            .FirstOrDefault(button => button.FocusState != FocusState.Unfocused)?.Tag;
        Files.Children.Clear();
        Files.Visibility = files.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Reveal.Visibility = files.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var file in files)
        {
            var name = new TextBlock { Text = file.FileName, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            var about = new TextBlock { Text = file.About, Opacity = 0.65, TextWrapping = TextWrapping.Wrap };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(name, $"{file.FileName}, {file.About}");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(about, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            var show = new Button { Content = "Show in Explorer", IsEnabled = file.CanBeShown, Tag = file.AssetId, Margin = new Thickness(0, 4, 0, 0) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(show, $"Show {file.FileName} in Explorer");
            show.Click += OnRevealOne;
            var row = new StackPanel();
            row.Children.Add(name);
            row.Children.Add(about);
            row.Children.Add(show);
            Files.Children.Add(row);

            // The list is drawn again when the details arrive: the keyboard stays on the button it was on.
            if (hadKeyboard is long id && id == file.AssetId)
            {
                show.Loaded += (_, _) => show.Focus(FocusState.Keyboard);
            }
        }
    }

    private async void OnRevealOne(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: long assetId })
        {
            await DoAsync((files, _, token) => files.RevealAsync(assetId, token));
        }
    }

    /// <summary>What needs the file itself is offered when the file can be reached.</summary>
    private void Act(bool can) => Reveal.IsEnabled = OpenFile.IsEnabled = CopyFile.IsEnabled = can;

    private void Step(int by)
    {
        var next = _index + by;
        if (IsOpen && _list is { } list && next >= 0 && next < list.Count)
        {
            _index = next;
            _ = LoadAsync();
        }
    }

    private void ZoomTo(float factor) =>
        Zoom.ChangeView(null, null, Math.Clamp(factor, Zoom.MinZoomFactor, Zoom.MaxZoomFactor));

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Escape:
                Close();
                break;
            case VirtualKey.Left or VirtualKey.Right when Zoom.ZoomFactor > 1.01f:
                return;     // zoomed in, the arrows move over the photo, as Up and Down do
            case VirtualKey.Left:
                Step(-1);
                break;
            case VirtualKey.Right:
                Step(1);
                break;
            case VirtualKey.Add or (VirtualKey)187:        // the plus beside Backspace
                ZoomTo(Zoom.ZoomFactor * 1.5f);
                break;
            case VirtualKey.Subtract or (VirtualKey)189:
                ZoomTo(Zoom.ZoomFactor / 1.5f);
                break;
            case VirtualKey.Number0 or VirtualKey.NumberPad0:
                ZoomTo(1);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    // The photo fills the room there is until it is zoomed.
    private void OnStageSized(object sender, SizeChangedEventArgs e) => (Large.MaxWidth, Large.MaxHeight) = (e.NewSize.Width, e.NewSize.Height);

    private void OnZoomToggle(object sender, DoubleTappedRoutedEventArgs e) => ZoomTo(Zoom.ZoomFactor > 1.01f ? 1 : 2.5f);

    private void OnPrevious(object sender, RoutedEventArgs e) => Step(-1);

    private void OnNext(object sender, RoutedEventArgs e) => Step(1);

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnAgain(object sender, RoutedEventArgs e) => _ = LoadAsync();

    private void OnAddToAlbum(object sender, RoutedEventArgs e)
    {
        if (_asset is { } asset)
        {
            AlbumAsked?.Invoke(asset);
        }
    }

    private void OnTags(object sender, RoutedEventArgs e)
    {
        if (_asset is { } asset)
        {
            TagsAsked?.Invoke(asset);
        }
    }

    private void OnNear(object sender, RoutedEventArgs e)
    {
        if (_asset is { } asset)
        {
            NearAsked?.Invoke(asset);
        }
    }

    private void OnSimilar(object sender, RoutedEventArgs e)
    {
        if (_asset is { } asset)
        {
            SimilarAsked?.Invoke(asset);
        }
    }

    private async void OnReveal(object sender, RoutedEventArgs e) => await DoAsync((files, asset, token) => files.RevealAsync(asset, token));

    private async void OnOpenFile(object sender, RoutedEventArgs e) => await DoAsync((files, asset, token) => files.OpenAsync(asset, token));

    private async void OnCopy(object sender, RoutedEventArgs e) =>
        await DoAsync(async (files, asset, token) => await files.CopyAsync((AssetInfo[])[asset], 1, token));

    /// <summary>Does something with the photo's file and says what came of it, when there is something to say.</summary>
    private async Task DoAsync(Func<PhotoFiles, AssetInfo, CancellationToken, Task<string?>> what)
    {
        if (_files is not { } files || _asset is not { } asset || _backend is not { } backend)
        {
            return;
        }

        Said.Text = "";
        try
        {
            var said = await what(files, asset, backend.Closing);
            if (_asset == asset)
            {
                Said.Text = said ?? "";
            }
        }
        catch (OperationCanceledException)
        {
            // The window is closing.
        }
        catch (Exception ex)
        {
            backend.Report("Something could not be done with a photo's file", ex);
            Said.Text = $"That did not work. {Backend.SeeLog}";
        }
    }
}
