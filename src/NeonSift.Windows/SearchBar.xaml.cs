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
    private bool _setting;      // the bar itself is changing a control, not the person

    public SearchBar() => InitializeComponent();

    /// <summary>The person asked for another search, or other filters.</summary>
    internal event Action<SearchChange>? Changed;

    internal event Action? BackAsked;

    internal event Action? ForwardAsked;

    internal void Start(Backend backend)
    {
        _backend = backend;
        _pause = DispatcherQueue.CreateTimer();
        _pause.Interval = s_pause;
        _pause.IsRepeating = false;
        _pause.Tick += (_, _) => Send(typing: true);
        Unloaded += (_, _) =>
        {
            _pause.Stop();
            _asking.End();
            _picturing.End();
        };
        _ = NameDrivesAsync();
    }

    /// <summary>Shows a search: the one just asked for, or the one Back led to.</summary>
    internal void Show(SearchQuery query, bool canGoBack, bool canGoForward)
    {
        _query = query;
        (BackButton.IsEnabled, ForwardButton.IsEnabled) = (canGoBack, canGoForward);

        // The box follows the search when someone else changed it (find similar, cleared,
        // Back), not while the person is typing ahead of the pause.
        if (!string.Equals(Box.Text.Trim(), query.Text.Trim(), StringComparison.Ordinal))
        {
            _pause?.Stop();
            _setting = true;
            Box.Text = query.Text;
            _setting = false;
        }

        Box.PlaceholderText = query.SimilarTo is null ? "Describe a photo: dog on a beach, red car at night" : "Or describe a photo in words";
        ShowAll.Visibility = query.IsActive || query.HasFilters ? Visibility.Visible : Visibility.Collapsed;
        ShowLike(query.SimilarTo);
        ShowChips();
        if (FiltersFlyout.IsOpen)
        {
            Tick();
        }
    }

    internal void FocusBox()
    {
        Box.Focus(FocusState.Keyboard);
        Box.SelectAll();
    }

    /// <summary>For when the button that was pressed is gone with what it cleared: the keyboard goes on from here.</summary>
    internal void FocusFilters() => FiltersButton.Focus(FocusState.Programmatic);

    // ---- the words ----

    private void OnTyped(object sender, TextChangedEventArgs e)
    {
        if (!_setting)
        {
            _pause?.Stop();
            _pause?.Start();
        }
    }

    private void OnBoxKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            Settle();
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Escape && (_query.IsActive || Box.Text.Length > 0))
        {
            Clear();
            e.Handled = true;
        }
    }

    private void OnBoxLeft(object sender, RoutedEventArgs e) => Settle();

    /// <summary>Enter, or the person leaving the box: what is typed is sent now, and what is typed next is another search.</summary>
    private void Settle()
    {
        _pause?.Stop();
        Send(typing: false);
    }

    // Words replace a photo being compared against: a search is one or the other.
    private void Send(bool typing)
    {
        var typed = Box.Text;
        var sent = _query.SimilarTo is null
            ? string.Equals(typed.Trim(), _query.Text.Trim(), StringComparison.Ordinal)
            : string.IsNullOrWhiteSpace(typed);
        if (!sent)
        {
            Changed?.Invoke(new SearchChange(_query with { Text = typed, SimilarTo = null }, typing));
        }
        else if (!typing)
        {
            Changed?.Invoke(new SearchChange(_query));      // ends the stretch of typing
        }
    }

    private void Clear()
    {
        _pause?.Stop();
        _setting = true;
        Box.Text = "";
        _setting = false;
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
        LikePicture.Source = null;
        if (photo?.ThumbnailKey is not { } key || _backend is not { } backend)
        {
            return;
        }

        try
        {
            var picture = backend.Pictures.Ready(key) ?? await backend.Pictures.LoadAsync(key, keep: false, turn.Token);
            if (turn.IsLatest)
            {
                LikePicture.Source = picture;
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
    }

    // ---- the filters in use ----

    private void ShowChips()
    {
        Chips.Children.Clear();
        foreach (var chip in FilterText.Chips(_query.Filter, _volumes))
        {
            var button = new Button { Content = $"{chip.Text}  ✕", Padding = new Thickness(10, 3, 10, 3), Tag = chip };
            AutomationProperties.SetName(button, $"Remove filter: {chip.Detail ?? chip.Text}");
            ToolTipService.SetToolTip(button, chip.Detail is null ? "Remove this filter" : $"{chip.Detail}. Click to remove this filter.");
            button.Click += OnChip;
            Chips.Children.Add(button);
        }

        ChipsRow.Visibility = Chips.Children.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnChip(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FilterChip chip })
        {
            Filter(chip.Without);
            FocusFilters();     // the chip is gone
        }
    }

    private void Filter(PhotoFilter filter) => Changed?.Invoke(new SearchChange(_query with { Filter = filter }));

    // ---- choosing filters ----

    // Asked each time the filters are opened: a scan may have found a new camera since.
    private async void OnFiltersOpening(object? sender, object e)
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
            await Task.WhenAll(choices, volumes);
            if (!turn.IsLatest)
            {
                return;
            }

            (_choices, _volumes) = (await choices, await volumes);
            FiltersNote.Visibility = Visibility.Collapsed;
            ShowChoices();
            ShowChips();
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
                FiltersNote.Text = "The engine is not answering, so these may not be all there is. Close this and open it again to ask anew.";
                FiltersNote.Visibility = Visibility.Visible;
            }
        }
    }

    // The drives' names, for the filters in use, before the filters are ever opened.
    private async Task NameDrivesAsync()
    {
        if (_backend is not { } backend)
        {
            return;
        }

        try
        {
            _volumes = await backend.Client.GetVolumesAsync(backend.Closing);
            ShowChips();
        }
        catch (OperationCanceledException)
        {
            // The window is closing.
        }
        catch (Exception ex) when (Retries.IsPassing(ex))
        {
            backend.Note("The drives could not be listed for the filters", ex);     // asked again when the filters are opened
        }
    }

    private void ShowChoices()
    {
        var filter = _query.Filter;

        // What is chosen is always in its list, or it would narrow the photos unseen: Back can
        // lead to a camera whose photos have gone.
        var unknown = filter.Volumes.Where(id => _volumes.All(volume => volume.VolumeId != id)).Select(id => (id, FilterText.Volume(null))).ToArray();
        var known = _volumes.Select(volume => (volume.VolumeId, FilterText.Volume(volume) + (volume.IsOnline ? null : " (not connected)")));
        Fill(Drives, unknown.Concat(known).ToArray(), _volumes.Count > 1 || unknown.Length > 0,      // with one drive there is nothing to choose
           
            now => now.Volumes, (now, chosen) => now with { Volumes = chosen, Folder = null });

        Fill(Cameras, With(_choices.Cameras, filter.Cameras).Select(camera => (camera, camera)).ToArray(), true,
            now => now.Cameras, (now, chosen) => now with { Cameras = chosen });

        var types = _choices.FileTypes.Any(type => type.StartsWith("raw:", StringComparison.Ordinal)) ? _choices.FileTypes.Prepend(PhotoFilter.AnyRaw).ToArray() : _choices.FileTypes;
        Fill(Types, With(types, filter.FileTypes).Select(type => (type, FilterText.FileType(type))).ToArray(), true,
            now => now.FileTypes, (now, chosen) => now with { FileTypes = chosen });
        Tick();
    }

    private static string[] With(IReadOnlyList<string> choices, IReadOnlyList<string> chosen) => chosen.Except(choices).Concat(choices).ToArray();

    /// <summary>
    /// One list of things to tick, several at once. The first child of the panel is its
    /// heading. The boxes are made once for each opening and follow the search from then on
    /// (<see cref="Tick"/>), so that the keyboard stays on the box that was just ticked.
    /// </summary>
    private void Fill<T>(StackPanel panel, IReadOnlyList<(T Value, string Name)> choices, bool offered, Func<PhotoFilter, IReadOnlyList<T>> chosen, Func<PhotoFilter, T[], PhotoFilter> with)
        where T : notnull
    {
        while (panel.Children.Count > 1)
        {
            panel.Children.RemoveAt(1);
        }

        panel.Visibility = offered && choices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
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

                // In the order of the list, so that the same things chosen are the same filter.
                var filter = _query.Filter;
                var now = chosen(filter).Where(other => !other.Equals(value)).ToList();
                if (box.IsChecked == true)
                {
                    now.Add(value);
                }

                Filter(with(filter, choices.Select(choice => choice.Value).Where(now.Contains).ToArray()));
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
        foreach (var panel in (StackPanel[])[Drives, Cameras, Types])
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
