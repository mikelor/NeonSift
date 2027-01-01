using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using NeonSift.Contracts;
using NeonSift.Presentation;
using NeonSift.WindowsApp.Services;
using Windows.System;

namespace NeonSift.WindowsApp;

/// <summary>
/// The search bar. It never changes the search itself: it says what the person asked for
/// (<see cref="Changed"/>), and shows whatever search it is then given (<see cref="Show"/>).
/// What a search is, how its filters are worded and what one stretch of typing means are in
/// <c>NeonSift.Presentation</c>, as for today's app.
/// </summary>
public sealed partial class SearchBar : UserControl
{
    /// <summary>How long typing must stop before a search is sent. Enter sends at once.</summary>
    private static readonly TimeSpan s_pause = TimeSpan.FromMilliseconds(280);

    private readonly Latest _asking = new();
    private readonly Latest _picturing = new();
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _pause;
    private Backend? _backend;
    private SearchQuery _query = SearchQuery.None;
    private IReadOnlyList<VolumeInfo> _volumes = [];
    private FilterChoices _choices = new([], []);
    private IReadOnlyList<TagInfo>? _tags;      // null until the engine has been asked
    private string? _note;      // why the lists may not be all there is, when the engine did not say
    private bool _setting;      // the bar itself is ticking boxes and setting days, not the person
    private string? _set;       // the words the bar itself put in the box, until the box has said so
    private bool _unfitted;     // what the filters say changed while one was open
    private string _fitted = "";    // what the filters said when the bar was last made to fit
    private AppBarButton? _next;    // where the keyboard goes once the button it is on is gone
    private bool _folderInUseOnly;     // there is no tree here to choose a folder in
    private string? _likeKey;   // the picture shown of the photo being compared with

    public SearchBar()
    {
        InitializeComponent();
        (DuplicatesLine.DynamicOverflowOrder, DuplicatesButton.DynamicOverflowOrder) = (FilterSlot.NotAFilter, FilterSlot.NotAFilter);     // under "More" before any filter
    }

    /// <summary>The person asked for another search, or other filters.</summary>
    internal event Action<SearchChange>? Changed;

    internal event Action? BackAsked;

    internal event Action? ForwardAsked;

    /// <summary>The person asked to choose a folder, which is done in the tree.</summary>
    internal event Action? FolderAsked;

    /// <summary>The person asked for every tag, to rename one or remove it everywhere.</summary>
    internal event Action? ManageTagsAsked;

    /// <summary>The person asked for the files whose contents are identical.</summary>
    internal event Action? DuplicatesAsked;

    internal void Start(Backend backend)
    {
        _backend = backend;
        _pause = DispatcherQueue.CreateTimer();
        _pause.Interval = s_pause;
        _pause.IsRepeating = false;
        _pause.Tick += (_, _) => Send(paused: true);
        Unloaded += (_, _) =>
        {
            _pause.Stop();
            _asking.End();
            _picturing.End();
        };
        _ = NameDrivesAsync();
        _ = NameTagsAsync();
    }

    /// <summary>Shows a search: the one just asked for, or the one Back led to.</summary>
    internal void Show(SearchQuery query, bool canGoBack, bool canGoForward)
    {
        var follows = SearchBox.Follows(_query, query, Box.Text);
        _query = query;
        (BackButton.IsEnabled, ForwardButton.IsEnabled) = (canGoBack, canGoForward);
        if (follows)
        {
            Put(query.Text);
        }

        Box.PlaceholderText = query.SimilarTo is null ? "Describe a photo: dog on a beach, red car at night" : "Or describe a photo in words";
        ShowAll.Visibility = query.IsActive || query.HasFilters ? Visibility.Visible : Visibility.Collapsed;
        ShowLike(query.SimilarTo);
        ShowSlots();
        Tick();
    }

    internal void FocusBox()
    {
        Box.Focus(FocusState.Keyboard);
        Box.SelectAll();
    }

    /// <summary>For when the button that was pressed is gone with what it cleared: the keyboard goes on from here.</summary>
    internal void FocusFilters() => TakenButton.Focus(FocusState.Programmatic);

    // ---- the words ----

    // The box says that its words changed a moment after they did, so a flag raised around
    // the change would be down again by then. The words themselves say whose change it was.
    private void Put(string words)
    {
        _pause?.Stop();
        if (!string.Equals(Box.Text, words, StringComparison.Ordinal))
        {
            _set = words;
            Box.Text = words;
        }
    }

    private void OnTyped(object sender, TextChangedEventArgs e)
    {
        if (_set is { } set && string.Equals(Box.Text, set, StringComparison.Ordinal))
        {
            _set = null;        // the bar's own change
            return;
        }

        _set = null;
        _pause?.Stop();
        _pause?.Start();
    }

    private void OnBoxKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            Settle(enter: true);
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Escape && (_query.IsActive || Box.Text.Length > 0))
        {
            // The words go, and the photo being compared with. The filters stay: they are in
            // view all the time now, and each has a button of its own. What is left is SearchBox's to say.
            Put("");
            Changed?.Invoke(new SearchChange(SearchBox.Escaped(_query)));
            e.Handled = true;
        }
    }

    private void OnBoxLeft(object sender, RoutedEventArgs e) => Settle(enter: false);

    /// <summary>
    /// Enter, or the person leaving the box: what is typed is sent now, and what is typed next
    /// is another search. Enter also runs the search on screen anew; leaving the box does not.
    /// </summary>
    private void Settle(bool enter)
    {
        _pause?.Stop();
        Send(paused: false, enter);
    }

    // What is sent when is SearchBox's to say, where it is tested.
    private void Send(bool paused, bool enter = false)
    {
        if (SearchBox.Typed(_query, Box.Text, paused, enter) is { } change)
        {
            Changed?.Invoke(change);
        }
    }

    // Everything goes, the filters too: this is "Show all photos".
    private void Clear()
    {
        Put("");
        Changed?.Invoke(new SearchChange(SearchQuery.None));
    }

    private void OnShowAll(object sender, RoutedEventArgs e)
    {
        Clear();
        FocusFilters();
    }

    private void OnBack(object sender, RoutedEventArgs e) => BackAsked?.Invoke();

    private void OnForward(object sender, RoutedEventArgs e) => ForwardAsked?.Invoke();

    // ---- the photo others are compared with ----

    private async void ShowLike(LikePhoto? photo)
    {
        var turn = _picturing.Begin(_backend?.Closing ?? CancellationToken.None);
        Like.Visibility = photo is null ? Visibility.Collapsed : Visibility.Visible;
        LikeName.Text = photo is null ? "" : $"Like {photo.FileName ?? "this photo"}";
        if (photo?.ThumbnailKey is { } same && same == _likeKey && LikePicture.Source is not null)
        {
            return;     // the same photo, within other filters: its picture stays as it is
        }

        (LikePicture.Source, _likeKey) = (null, null);
        if (photo?.ThumbnailKey is not { } key || _backend is not { } backend)
        {
            return;
        }

        try
        {
            // As small as it is drawn. What the grid holds of it will do as well.
            var side = (int)Math.Ceiling(LikePicture.Width * (XamlRoot?.RasterizationScale ?? 1));
            var picture = backend.Pictures.Ready(key, side) ?? await backend.Pictures.LoadAsync(key, side, keep: false, turn.Token);
            if (turn.IsLatest)
            {
                (LikePicture.Source, _likeKey) = (picture, key);
            }
        }
        catch (OperationCanceledException)
        {
            // Another search by now, or the window is closing.
        }
        catch (Exception ex) when (Retries.IsPassing(ex))
        {
            backend.Note("The picture of the photo being compared with could not be fetched", ex);     // its name says which it is
        }
        catch (Exception ex)
        {
            backend.Report("The picture of the photo being compared with could not be shown", ex);
        }
    }

    // ---- the filters in use ----

    // What each says and whether it is in use is FilterText's to say, where it is tested.
    private void ShowSlots()
    {
        var slots = FilterText.Slots(_query.Filter, _volumes, _tags);
        foreach (var slot in slots)
        {
            var (button, off) = Buttons(slot.Kind);
            button.Label = slot.Label;
            (button.DynamicOverflowOrder, off.DynamicOverflowOrder) = (slot.GivesWay, slot.GivesWay);     // the two go under "More" together
            ToolTipService.SetToolTip(button, slot.Detail ?? Hint(slot.Kind));
            AutomationProperties.SetHelpText(button, slot.Detail ?? "");      // the names, when the label only counts them
            if (_folderInUseOnly && slot.Kind == FilterKind.Folder)
            {
                button.Visibility = slot.InUse ? Visibility.Visible : Visibility.Collapsed;
            }

            off.Label = slot.Removal;       // read out, and shown when the bar has put it under "More"
            off.Tag = slot;
            off.Visibility = slot.InUse ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetName(off, slot.Removal);
            ToolTipService.SetToolTip(off, slot.Removal);
        }

        var said = string.Join('\n', slots.Select(slot => slot.Label));
        if (!string.Equals(said, _fitted, StringComparison.Ordinal))
        {
            _fitted = said;
            Refit();
        }
    }

    // The bar puts under "More" what does not fit, and takes it back only when it is itself
    // made wider: not when a filter taken off leaves room. So it is made to fit anew. Not
    // while a list is open, though: the button the list hangs from could move from under it.
    private void Refit()
    {
        if (AnyOpen())
        {
            _unfitted = true;
            return;
        }

        // Fitting anew takes the buttons out and puts them back, and the keyboard would be
        // left nowhere: it goes back to the button it was on, once that is in place again.
        var held = _next ?? Held();
        _next = null;
        _unfitted = false;
        Filters.IsDynamicOverflowEnabled = false;
        Filters.IsDynamicOverflowEnabled = true;
        Filters.UpdateLayout();     // now, and not at the bar's leisure: a button focused before it is moved loses the keyboard again
        if (held is not null)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => held.Focus(FocusState.Programmatic));
        }
    }

    // The filter's button the keyboard is on, if it is on one.
    private AppBarButton? Held() =>
        XamlRoot is { } root && FocusManager.GetFocusedElement(root) is AppBarButton button && Filters.PrimaryCommands.Contains(button) ? button : null;

    // One stop for Tab, with the arrow keys between the filters, as a toolbar is. The bar
    // leaves each of its buttons a stop of its own unless the part that holds them is told.
    private void OnFiltersLoaded(object sender, RoutedEventArgs e)
    {
        // Shortcut: this depends on the name of a part of CommandBar's template. Check it when
        // WinUI is upgraded; the log says when it is not found, and Tab then stops on each button.
        if (Part(Filters, "PrimaryItemsControl") is Control held)
        {
            held.TabFocusNavigation = KeyboardNavigationMode.Once;
        }
        else
        {
            _backend?.Note("The filters are not one stop for Tab", new InvalidOperationException("CommandBar has no part called PrimaryItemsControl."));
        }
    }

    private static FrameworkElement? Part(DependencyObject within, string called)
    {
        for (var at = 0; at < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(within); at++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(within, at);
            if (child is FrameworkElement element && element.Name == called)
            {
                return element;
            }

            if (Part(child, called) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    // Asked of the lists themselves and not counted as they open and close: one taken down
    // without saying it closed would leave a count that never comes back to nought.
    private bool AnyOpen() =>
        TakenButton.Flyout?.IsOpen == true || DriveButton.Flyout?.IsOpen == true || CameraButton.Flyout?.IsOpen == true || TypeButton.Flyout?.IsOpen == true
        || TagButton.Flyout?.IsOpen == true;

    private void OnFilterClosed(object? sender, object e)
    {
        if (_unfitted)
        {
            Refit();
        }
    }

    private static string Hint(FilterKind kind) => kind switch
    {
        FilterKind.Taken => "Narrow the photos by the day they were taken",
        FilterKind.Drive => "Narrow the photos by the drive they are on",
        FilterKind.Folder => "Choose a folder in the tree",
        FilterKind.Camera => "Narrow the photos by the camera that took them",
        FilterKind.Tag => "Narrow the photos by the tags you put on them",
        _ => "Narrow the photos by the kind of file",
    };

    private (AppBarButton Button, AppBarButton Off) Buttons(FilterKind kind) => kind switch
    {
        FilterKind.Taken => (TakenButton, TakenOff),
        FilterKind.Drive => (DriveButton, DriveOff),
        FilterKind.Folder => (FolderButton, FolderOff),
        FilterKind.Camera => (CameraButton, CameraOff),
        FilterKind.Tag => (TagButton, TagOff),
        _ => (TypeButton, TypeOff),
    };

    private void OnOff(object sender, RoutedEventArgs e)
    {
        if (sender is AppBarButton { Tag: FilterSlot slot })
        {
            _next = Buttons(slot.Kind).Button;      // the button pressed is gone
            Filter(slot.Without);
            if (_next is { } left && !_unfitted)
            {
                // The bar was not made to fit anew, so nothing took the keyboard there. It is
                // taken now, and not left to pull the keyboard away at some later fitting.
                _next = null;
                left.Focus(FocusState.Programmatic);
            }
        }
    }

    private void OnFolder(object sender, RoutedEventArgs e) => FolderAsked?.Invoke();

    private void OnDuplicates(object sender, RoutedEventArgs e) => DuplicatesAsked?.Invoke();

    private void OnManageTags(object sender, RoutedEventArgs e)
    {
        TagButton.Flyout?.Hide();       // the question is asked over the window, not over this list
        ManageTagsAsked?.Invoke();
    }

    /// <summary>Tags were added, renamed or removed: they are asked for again, for the filter's name and its list.</summary>
    internal void TagsChanged() => _ = NameTagsAsync();

    // The tags' names, for the filter in use, before the filter is ever opened. Asked once; opening the filter asks again.
    private async Task NameTagsAsync()
    {
        if (_backend is not { } backend)
        {
            return;
        }

        try
        {
            _tags = await backend.Client.GetTagsAsync(backend.Closing);
            ShowSlots();
            if (TagButton.Flyout?.IsOpen == true)
            {
                ShowChoices();
            }
        }
        catch (OperationCanceledException)
        {
            // The window is closing.
        }
        catch (Exception ex) when (Retries.IsPassing(ex))
        {
            backend.Note("The tags could not be listed for the filters", ex);     // asked again when the filter is opened
        }
        catch (Exception ex)
        {
            backend.Report("The tags could not be listed for the filters", ex);
        }
    }

    /// <summary>For when the screen of identical files is closed: the keyboard goes back to the button that opened it.</summary>
    internal void FocusDuplicates() => DuplicatesButton.Focus(FocusState.Programmatic);

    /// <summary>
    /// In an open album: the identical files are the whole library's, and are not offered
    /// from inside one. Nor is Folder, which goes to the tree of folders, and an album has none.
    /// </summary>
    internal void ForAlbum() =>
        (DuplicatesLine.Visibility, DuplicatesButton.Visibility, FolderButton.Visibility) = (Visibility.Collapsed, Visibility.Collapsed, Visibility.Collapsed);

    /// <summary>
    /// Over the map: no identical files, and Folder only while one is in use, to see which and
    /// take it off. The tree a folder is chosen in is in Photos.
    /// </summary>
    internal void ForMap()
    {
        (DuplicatesLine.Visibility, DuplicatesButton.Visibility, _folderInUseOnly) = (Visibility.Collapsed, Visibility.Collapsed, true);
        ShowSlots();
    }

    private void Filter(PhotoFilter filter) => Changed?.Invoke(new SearchChange(_query with { Filter = filter }));

    // ---- choosing filters ----

    // Asked each time a filter is opened: a scan may have found a new camera since.
    // Nothing may leave this: it is called by the list as it opens, and what it lets out ends the app.
    private async void OnFilterOpening(object? sender, object e)
    {
        try
        {
            await AskChoicesAsync();
        }
        catch (Exception ex)
        {
            _backend?.Report("A filter's list could not be shown", ex);
        }
    }

    private async Task AskChoicesAsync()
    {
        ShowChoices();
        if (_backend is not { } backend)
        {
            return;
        }

        var turn = _asking.Begin(backend.Closing);
        try
        {
            var choices = backend.Client.GetFilterChoicesAsync(turn.Token);
            var volumes = backend.Client.GetVolumesAsync(turn.Token);
            var tags = backend.Client.GetTagsAsync(turn.Token);
            await Task.WhenAll(choices, volumes, tags);
            if (!turn.IsLatest)
            {
                return;
            }

            (_choices, _volumes, _tags) = (await choices, await volumes, await tags);
            _note = null;
            ShowChoices();
            ShowSlots();
        }
        catch (OperationCanceledException)
        {
            // Opened again, or the window is closing.
        }
        catch (Exception ex) when (Retries.IsPassing(ex))
        {
            backend.Note("What there is to filter by could not be listed", ex);
            if (turn.IsLatest)
            {
                _note = "The engine is not answering, so these may not be all there is. Close this and open it again to ask anew.";
                ShowChoices();
            }
        }
        catch (Exception ex)
        {
            backend.Report("What there is to filter by could not be shown", ex);
            if (turn.IsLatest)
            {
                _note = $"These may not be all there is. {Backend.SeeLog}";
                ShowChoices();
            }
        }
    }

    // The drives' names, for the filters in use, before a filter is ever opened. Asked
    // until there is an answer: without it a drive chosen has no name to be shown by.
    private async Task NameDrivesAsync()
    {
        if (_backend is not { } backend)
        {
            return;
        }

        try
        {
            for (var failures = 1; ; failures++)
            {
                try
                {
                    var volumes = await backend.Client.GetVolumesAsync(backend.Closing);
                    if (_volumes.Count == 0)        // unless the filters were opened meanwhile, and asked themselves
                    {
                        _volumes = volumes;
                        ShowSlots();
                    }

                    return;
                }
                catch (Exception ex) when (Retries.IsPassing(ex, backend.Closing))
                {
                    backend.Note($"The drives could not be listed for the filters (try {failures})", ex);
                }

                await Task.Delay(Retries.PauseAfter(failures), backend.Closing);
            }
        }
        catch (OperationCanceledException)
        {
            // The window is closing.
        }
        catch (Exception ex)
        {
            backend.Report("The drives could not be listed for the filters", ex);     // asked again when the filters are opened
        }
    }

    private void ShowChoices()
    {
        var filter = _query.Filter;

        // What is chosen is always in its list, or it would narrow the photos unseen: Back can
        // lead to a camera whose photos have gone.
        var unknown = filter.Volumes.Where(id => _volumes.All(volume => volume.VolumeId != id)).Select(id => (id, FilterText.Volume(null))).ToArray();
        var known = _volumes.Select(volume => (volume.VolumeId, FilterText.Volume(volume) + (volume.IsOnline ? null : " (not connected)")));
        Fill(Drives, unknown.Concat(known).ToArray(), "No drive holds photos yet.",
            now => now.Volumes, (now, chosen) => now with { Volumes = chosen, Folder = null });

        Fill(Cameras, With(_choices.Cameras, filter.Cameras).Select(camera => (camera, camera)).ToArray(), "No photo read so far names its camera.",
            now => now.Cameras, (now, chosen) => now with { Cameras = chosen });

        var types = _choices.FileTypes.Any(type => type.StartsWith("raw:", StringComparison.Ordinal)) ? _choices.FileTypes.Prepend(PhotoFilter.AnyRaw).ToArray() : _choices.FileTypes;
        Fill(Types, With(types, filter.FileTypes).Select(type => (type, FilterText.FileType(type))).ToArray(), "No photos yet.",
            now => now.FileTypes, (now, chosen) => now with { FileTypes = chosen });

        var tags = _tags ?? [];
        var gone = filter.Tags.Where(id => tags.All(tag => tag.TagId != id)).Select(id => (id, FilterText.Tag(_tags, id)));
        Fill(Tags, gone.Concat(tags.Select(tag => (tag.TagId, TagsText.Row(tag)))).ToArray(), TagsText.ManageNone,
            now => now.Tags, (now, chosen) => now with { Tags = chosen });
        ManageTags.Visibility = tags.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        Tick();
    }

    private static string[] With(IReadOnlyList<string> choices, IReadOnlyList<string> chosen) => chosen.Except(choices).Concat(choices).ToArray();

    /// <summary>
    /// One list of things to tick, several at once. The boxes are made once for each opening
    /// and follow the search from then on (<see cref="Tick"/>), so that the keyboard stays on
    /// the box that was just ticked.
    /// </summary>
    private void Fill<T>(StackPanel panel, IReadOnlyList<(T Value, string Name)> choices, string none, Func<PhotoFilter, IReadOnlyList<T>> chosen, Func<PhotoFilter, T[], PhotoFilter> with)
        where T : notnull
    {
        panel.Children.Clear();
        if ((_note ?? (choices.Count == 0 ? none : null)) is { } said)
        {
            panel.Children.Add(new TextBlock { Text = said, TextWrapping = TextWrapping.Wrap, Foreground = Foreground });
        }

        foreach (var (value, name) in choices)
        {
            Func<PhotoFilter, bool> isChosen = filter => chosen(filter).Contains(value);
            var box = new CheckBox { Content = name, MinWidth = 0, Tag = isChosen };
            void Ticked(object sender, RoutedEventArgs e)
            {
                if (_setting)
                {
                    return;
                }

                var filter = _query.Filter;
                Filter(with(filter, SearchBox.Ticked(choices.Select(choice => choice.Value).ToArray(), chosen(filter), value, box.IsChecked == true)));
            }

            box.Checked += Ticked;
            box.Unchecked += Ticked;
            panel.Children.Add(box);
        }
    }

    /// <summary>Makes what is ticked, and the days, those of the search as it stands.</summary>
    private void Tick()
    {
        var filter = _query.Filter;
        _setting = true;
        From.Date = Day(filter.CapturedFrom);
        To.Date = Day(filter.CapturedTo);
        foreach (var panel in (StackPanel[])[Drives, Cameras, Types, Tags])
        {
            foreach (var box in panel.Children.OfType<CheckBox>())
            {
                box.IsChecked = box.Tag is Func<PhotoFilter, bool> isChosen && isChosen(filter);
            }
        }

        _setting = false;
    }

    private void OnDay(CalendarDatePicker sender, CalendarDatePickerDateChangedEventArgs args)
    {
        if (!_setting)
        {
            Filter(_query.Filter with { CapturedFrom = Day(From.Date), CapturedTo = Day(To.Date) });
        }
    }

    // A day as the person's own calendar has it, whatever the hour the control attaches.
    private static DateOnly? Day(DateTimeOffset? date) => date is { } day ? DateOnly.FromDateTime(day.LocalDateTime) : null;

    private static DateTimeOffset? Day(DateOnly? day) =>
        day is { } date ? new DateTimeOffset(date.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Local)) : null;
}
