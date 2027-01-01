using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.Presentation;
using NeonSift.WindowsApp.Services;
using Windows.System;
using Windows.UI.Core;

namespace NeonSift.WindowsApp;

/// <summary>
/// The photos where they were taken, with the search and the filters of Photos. The map's pictures
/// are off until the person has been told what is sent and to whom and said yes; with none, for
/// whatever reason, the photos are in the same places on plain ground. Which photos are shown and
/// what is said of them are in <c>NeonSift.Presentation</c>, where they are tested.
/// </summary>
public sealed partial class MapPage : UserControl
{
    /// <summary>How often the engine is asked why pictures are missing, while they are: each that fails is a reason to ask.</summary>
    private static readonly TimeSpan s_pause = TimeSpan.FromSeconds(2);

    private readonly Backend _backend;
    private readonly PhotoFiles _files;
    private readonly SearchHistory _history;
    private readonly CancellationTokenSource _leaving;
    private readonly MapPhotos _photos;
    private readonly Latest _showing = new();
    private readonly Latest _opening = new();
    private readonly Action _onContent;
    private IReadOnlyList<RootInfo> _roots = [];
    private SearchQuery _query;
    private string? _searching;         // what to say while a search is waited for
    private bool _failed;               // in place of the markers is why there are none
    private MapSetup? _map;
    private bool _notNow;               // the question was answered so; asked again when the person wants it, or the app starts again
    private bool _missing;              // a picture in view did not come
    private bool _asking;
    private bool _askAgain;
    private bool _changedMeanwhile;     // the library did, while another screen was shown
    private PhotoList? _list;           // the photos of the group that is open, on the map or in the strip
    private Action<int>? _back;         // to where the photo in the viewer was opened from
    private int _shown;                 // how many photos it had when it was opened: more, or fewer, may open the other way
    private readonly MapChoice _choice = new(TimeProvider.System);
    private GridLead? _lead;

    /// <param name="before">The map this one takes the place of, when the engine started again: the search, the place and the zoom are as they were.</param>
    internal MapPage(Backend backend, MapPage? before = null)
    {
        _backend = backend;
        _files = new PhotoFiles(backend);
        _history = before?._history ?? new SearchHistory();
        _query = _history.Current;
        _notNow = before?._notNow ?? false;
        _leaving = CancellationTokenSource.CreateLinkedTokenSource(backend.Closing);
        _photos = new MapPhotos(backend.Client, TimeProvider.System, _leaving.Token, backend.Note);
        InitializeComponent();

        Options.Content = MapText.Options;
        Server.Text = MapText.ServerCommand;
        (QuestionHeading.Text, Devices.Text, CanBeTurnedOff.Text) = (MapText.Question, MapText.Devices, MapText.TurnOff);
        (Yes.Content, No.Content, OtherServer.Content) = (MapText.Yes, MapText.No, MapText.ServerCommand);
        AskAgain.Content = MapText.TurnOnCommand;

        if (before is { Map.View: { IsEmpty: false } view })
        {
            Map.OpenAt(view);
        }

        Map.Start(backend);
        Map.Moved += view =>
        {
            Watch(_photos.LookAsync(view), "The photos on the map could not be shown");
            OfferCloser();
        };
        Map.Chosen += group => _ = ChooseAsync(group);
        Map.PhotoChosen += index => View(_list, index, BackToGroup);
        Map.PictureCame += OnPicture;
        Map.Covered += () =>
        {
            _missing = false;
            ShowTrouble();
        };
        Map.WentWrong += ex => _backend.Report("The map could not be drawn", ex);
        _photos.Changed += ShowGroups;

        Bar.Start(backend);
        Bar.ForMap();
        Bar.Changed += Go;
        Bar.BackAsked += Back;
        Bar.ForwardAsked += Forward;
        Bar.FolderAsked += () => FolderAsked?.Invoke();
        Bar.ManageTagsAsked += () => _ = ManageTagsAsync();

        Strip.Pointed += Map.PointOut;
        Strip.OpenAsked += index => View(_list, index, BackToGroup);
        Strip.CloserAsked += group => Map.Closer(group);
        Strip.CloseAsked += CloseGroup;

        // What comes up over the map while a web is open would lie over its photos.
        Over.SizeChanged += (_, e) => Map.CoveredAbove = e.NewSize.Height > 0 ? e.NewSize.Height + 12 : 0;

        Viewer.Closed += index =>
        {
            Behind(Visibility.Visible);
            _back?.Invoke(index);
        };
        Viewer.SimilarAsked += photo =>
        {
            Viewer.Close();
            Go(new SearchChange(_query with { Text = string.Empty, SimilarTo = LikePhoto.Of(photo) }));
        };
        Viewer.AlbumAsked += photo => _ = AlbumDialogs.AddAsync(XamlRoot, _backend, null, Only(photo), not: null, said => Viewer.SayOf(photo, said));
        Viewer.TagsAsked += photo => _ = TagDialogs.AskAsync(XamlRoot, _backend, null, Only(photo), said => Viewer.SayOf(photo, said), () => AfterTagsAsync(photo));

        // Also when a control under the mouse took the press for itself.
        Root.AddHandler(PointerPressedEvent, new PointerEventHandler(OnAnyPress), handledEventsToo: true);
        Root.AddHandler(CharacterReceivedEvent, new Windows.Foundation.TypedEventHandler<UIElement, CharacterReceivedRoutedEventArgs>(OnAnyCharacter), handledEventsToo: false);

        // Raised on another thread, and for as long as the app runs: this screen listens only while there is one.
        _onContent = () => DispatcherQueue.TryEnqueue(OnContent);
        Loaded += (_, _) =>
        {
            backend.Library.ContentChanged += _onContent;
            backend.Library.Start();
        };
        Unloaded += (_, _) =>
        {
            backend.Library.ContentChanged -= _onContent;
            _leaving.Cancel();
            _showing.End();
            _opening.End();
            Viewer.Close();
        };

        Bar.Show(_query, _history.CanGoBack, _history.CanGoForward);
        _ = ShowAsync(_query);
        _ = NameFoldersAsync();
        AskAboutMap();
    }

    /// <summary>The searches made here.</summary>
    internal SearchHistory History => _history;

    /// <summary>The person asked for a part of Settings from a message here.</summary>
    internal event Action<SettingsPart>? SettingsAsked;

    /// <summary>The person asked to choose a folder, which is done in the tree in Photos.</summary>
    internal event Action? FolderAsked;

    /// <summary>The search made in Photos meanwhile, which the map takes up: it is one search, looked at in two ways.</summary>
    internal void Take(SearchQuery query)
    {
        if (!query.IsSameAs(_history.Current))
        {
            Viewer.Close();
            Go(new SearchChange(query));
        }
    }

    /// <summary>Another screen is shown in place of this one. It is hidden and not unloaded, so it is told.</summary>
    internal void Hidden() => Map.IsWatched = false;

    /// <inheritdoc cref="Hidden"/>
    internal void Shown()
    {
        Map.IsWatched = true;
        AskAboutMap();
        if (_changedMeanwhile)
        {
            OnContent();
        }
    }

    internal void TakeKeyboard() => (Viewer.IsOpen ? Viewer : Question.Visibility == Visibility.Visible ? Yes : (Control)Map).Focus(FocusState.Programmatic);

    private static PhotoTargets Only(AssetInfo photo) => new(new (long, AssetInfo?)[] { (photo.AssetId, photo) }, FromTheStart: false, Asked: 1);

    // What nobody waits for reports what it did not expect: in the trial such an error went unseen, and the map had no markers.
    private async void Watch(Task work, string what)
    {
        try
        {
            await work;
        }
        catch (OperationCanceledException)
        {
            // The screen or the window is going.
        }
        catch (Exception ex)
        {
            _backend.Report(what, ex);
        }
    }

    // ---- the map's pictures ----

    /// <summary>
    /// Asks the engine whether the map is on and why pictures are missing. However many ask at once it is asked
    /// once, and then not again for a moment; what is asked for meanwhile is asked after that.
    /// </summary>
    private async void AskAboutMap()
    {
        _askAgain = true;
        if (_asking)
        {
            return;
        }

        _asking = true;
        var failures = 0;
        try
        {
            while (_askAgain)
            {
                _askAgain = false;
                try
                {
                    Show(await _backend.Client.GetMapAsync(_leaving.Token));
                    failures = 0;
                }
                catch (Exception ex) when (Retries.IsPassing(ex, _leaving.Token))
                {
                    _backend.Note("Whether the map is on could not be asked", ex);
                    _askAgain = Map.IsWatched;      // else when it is next shown
                    failures++;
                }

                var pause = failures == 0 ? s_pause : Retries.PauseAfter(failures);
                await Task.Delay(pause > s_pause ? pause : s_pause, _leaving.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // The screen or the window is going.
        }
        catch (Exception ex)
        {
            _backend.Report("Whether the map is on could not be asked", ex);
        }
        finally
        {
            _asking = false;
        }
    }

    private void OnPicture(bool came)
    {
        _missing |= !came;
        if (!came || Trouble.Visibility == Visibility.Visible)
        {
            AskAboutMap();      // it may be off by now, or its server not answering, or answering again
        }
    }

    private void Show(MapSetup map)
    {
        if (_map is null || _map.IsOn != map.IsOn || _map.Server != map.Server || _map.Address != map.Address || _map.MaxZoom != map.MaxZoom)
        {
            Map.UsePictures(map.IsOn ? (tile, token) => _backend.Client.GetMapTileAsync(tile.Zoom, tile.X, tile.Y, token) : null, map.MaxZoom);
        }

        _map = map;
        Map.ShowCredit(map.IsOn ? map.Credit : null, map.CreditUrl);
        WhatIsSent.Text = MapText.WhatIsSent(map);
        Options.IsEnabled = true;
        OnOff.Text = map.IsOn ? MapText.TurnOffCommand : MapText.TurnOnCommand;
        Question.Visibility = Visible(!map.IsOn && !_notNow);
        if (Question.Visibility == Visibility.Visible)
        {
            Map.CloseWeb();     // it would be partly under the question
        }

        AskAgain.Visibility = Visible(!map.IsOn);

        ShowTrouble();
        ShowMessage();      // not over the question
    }

    private void ShowTrouble()
    {
        var trouble = _map switch
        {
            null => null,
            { IsOn: true } map => MapText.Trouble(map, _missing),
            _ => _notNow ? MapText.Off : null,
        };
        Trouble.Visibility = Visible(trouble is not null);
        if (TroubleText.Text != (trouble ?? ""))
        {
            Live.Say(TroubleText, trouble ?? "");
        }
    }

    private async void OnYes(object sender, RoutedEventArgs e)
    {
        Yes.IsEnabled = No.IsEnabled = false;
        var wrong = await MapDialogs.ChangeAsync(_backend, async () => Show(await _backend.Client.TurnMapOnAsync(_backend.Closing)));
        Yes.IsEnabled = No.IsEnabled = true;
        QuestionProblem.Visibility = Visible(wrong is not null);
        Live.Say(QuestionProblem, wrong ?? "");
        TakeKeyboard();     // the map's when it is on, and the button's again when it is not
    }

    private void OnNo(object sender, RoutedEventArgs e)
    {
        _notNow = true;
        QuestionProblem.Visibility = Visibility.Collapsed;
        ShowAgain();
        Map.Focus(FocusState.Programmatic);
    }

    // The question again, with what is sent: a yes is never given without it.
    private void OnAskAgain(object sender, RoutedEventArgs e)
    {
        _notNow = false;
        ShowAgain();
        Yes.Focus(FocusState.Programmatic);
    }

    private void ShowAgain()
    {
        if (_map is { } map)
        {
            Show(map);
        }
    }

    private async void OnOnOff(object sender, RoutedEventArgs e)
    {
        if (_map is not { IsOn: true })
        {
            OnAskAgain(sender, e);
            return;
        }

        _notNow = true;     // it was just turned off: the question is not put at once
        var wrong = await MapDialogs.ChangeAsync(_backend, async () => Show(await _backend.Client.TurnMapOffAsync(_backend.Closing)));
        Live.Say(Said, wrong ?? "");
        AskAboutMap();      // one that could not be written down is off all the same
    }

    private async void OnServer(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_map is { } map && await MapDialogs.ChooseServerAsync(XamlRoot, _backend, map) is { } changed)
            {
                _notNow = false;        // about this server the person has not been asked
                Show(changed);
                Yes.Focus(FocusState.Programmatic);
            }
        }
        catch (Exception ex)
        {
            _backend.Report("Another map server could not be chosen", ex);
        }
    }

    // ---- the search ----

    private void Go(SearchChange change)
    {
        if (_history.Show(change))
        {
            Apply(_history.Current);
        }
        else
        {
            _query = _history.Current;
            if (change.Reruns)
            {
                _ = ShowAsync(_query);
            }
        }
    }

    // An open photo is closed, and that is all: the search stays the one the photo was found in.
    private void Back() => Step(Viewer.IsOpen ? null : _history.Back());

    private void Forward()
    {
        if (!Viewer.IsOpen)
        {
            Step(_history.Forward());
        }
    }

    private void Step(SearchQuery? to)
    {
        Viewer.Close();
        if (to is not null)
        {
            Apply(to);
        }
    }

    private void Apply(SearchQuery query)
    {
        _query = query;
        Bar.Show(query, _history.CanGoBack, _history.CanGoForward);
        _ = ShowAsync(query);
    }

    private async Task ShowAsync(SearchQuery query)
    {
        var turn = _showing.Begin(_leaving.Token);
        _opening.End();
        CloseGroup();       // it is of the search before
        Said.Text = "";
        _searching = query.IsActive ? SearchText.Searching(query) : null;
        if (_searching is not null)
        {
            Count.Text = _searching;
        }

        try
        {
            _failed = false;
            await _photos.ShowAsync(query, turn.Token);
            if (turn.IsLatest)
            {
                _searching = null;
                ShowGroups();
            }
        }
        catch (OperationCanceledException)
        {
            // Another search was made, or the screen is going.
        }
        catch (NeonSiftApiException ex)
        {
            if (turn.IsLatest)
            {
                None(SearchText.RefusalHeading(ex.Error), SearchText.RefusalText(ex.Error), lead: SearchText.RefusalLead(ex.Error));
            }
        }
        catch (Exception ex) when (Retries.IsPassing(ex))
        {
            _backend.Note("The search could not be run", ex);
            if (turn.IsLatest)
            {
                None("The engine is not answering", "NeonSift could not reach its engine. It may be starting.", again: true);
            }
        }
        catch (Exception ex)
        {
            _backend.Report("The search could not be shown on the map", ex);
            if (turn.IsLatest)
            {
                None("The photos could not be shown", Backend.SeeLog, again: true);
            }
        }

        void None(string heading, string text, bool again = false, GridLead? lead = null)
        {
            (_failed, _searching) = (true, null);
            Place.Text = LibraryText.Heading(query, _roots);
            Count.Text = "";
            Map.Show([]);
            Tell(heading, text, again: again, lead: lead);
        }
    }

    private void ShowGroups()
    {
        if (_failed)
        {
            return;     // these are of the search before
        }

        Place.Text = LibraryText.Heading(_photos.Query, _roots);
        if (_photos.IsUnanswered)
        {
            Count.Text = "";        // the markers stay: they are where they were
            Tell(MapText.NoAnswerHeading, MapText.NoAnswerText);
        }
        else if (_photos.Refusal is { } refusal)
        {
            Map.Show([]);
            Count.Text = _searching ?? "";
            Tell("The photos could not be put on the map", refusal.Message, again: true);
        }
        else if (_photos.Groups is { } groups)
        {
            Map.Show(groups.Groups);
            var note = MapText.Note(_photos.Query, groups, _photos.Found);
            var said = _searching ?? note.Count;
            if (Count.Text != said)
            {
                Live.Say(Count, said);
            }

            Tell(note.Heading, note.Text, clear: note.OffersClearing, lead: note.Lead);
        }
    }

    private void Tell(string? heading, string? text, bool again = false, bool clear = false, GridLead? lead = null)
    {
        _lead = lead;
        Lead.Content = lead?.Label ?? "";
        (Lead.Visibility, ClearFilters.Visibility, Again.Visibility) = (Visible(lead is not null), Visible(clear), Visible(again));
        MessageHeading.Text = heading ?? "";
        MessageText.Text = text ?? "";
        ShowMessage();
    }

    private void ShowMessage() => Message.Visibility = Visible(MessageHeading.Text.Length > 0 && Question.Visibility == Visibility.Collapsed);

    private void OnAgain(object sender, RoutedEventArgs e) => _ = ShowAsync(_query);

    private void OnLead(object sender, RoutedEventArgs e)
    {
        if (_lead is { } lead)
        {
            SettingsAsked?.Invoke(lead.Part);
        }
    }

    private void OnClearFilters(object sender, RoutedEventArgs e)
    {
        Go(new SearchChange(_query with { Filter = PhotoFilter.None }));
        Bar.FocusFilters();     // the button that was pressed goes with the message it was in
    }

    // Photos were added, got their position, or a drive came or went.
    private void OnContent()
    {
        _changedMeanwhile = !Map.IsWatched;
        if (_changedMeanwhile || _leaving.IsCancellationRequested)
        {
            return;
        }

        if (_failed && Again.Visibility == Visibility.Visible)
        {
            _ = ShowAsync(_query);      // the engine is back
        }
        else
        {
            Watch(_photos.RenewAsync(), "The photos on the map could not be brought up to date");
            Watch(RenewGroupAsync(), "The photos of a group could not be brought up to date");
        }
    }

    // The watched folders' names, for the heading over the photos of one drive.
    private async Task NameFoldersAsync()
    {
        try
        {
            _roots = await _backend.Client.GetRootsAsync(_leaving.Token);
            Place.Text = LibraryText.Heading(_failed ? _query : _photos.Query, _roots);
        }
        catch (OperationCanceledException)
        {
            // The screen or the window is going.
        }
        catch (Exception ex)
        {
            _backend.Note("The watched folders could not be listed for the map", ex);       // the filters above say which drive it is
        }
    }

    private async Task ManageTagsAsync()
    {
        try
        {
            var (changed, removed) = await TagDialogs.ManageAsync(XamlRoot, _backend);
            if (changed && _query.Filter.Tags.Intersect(removed).Any())
            {
                Bar.TagsChanged();
                Go(new SearchChange(_query with { Filter = _query.Filter with { Tags = _query.Filter.Tags.Except(removed).ToArray() } }));
            }
            else if (changed)
            {
                await AfterTagsAsync(null);
            }
        }
        catch (OperationCanceledException)
        {
            // The window is closing.
        }
        catch (Exception ex)
        {
            _backend.Report("The tags could not be shown", ex);
            Live.Say(Said, AlbumsText.Failure(TagsText.ListFailed, Backend.SeeLog));
        }
    }

    // Tags changed: the toolbar names them anew, the open photo lists its own anew, and photos shown for a tag are asked for again.
    private async Task AfterTagsAsync(AssetInfo? viewed)
    {
        Bar.TagsChanged();
        if (viewed is not null)
        {
            await Viewer.TagsChangedAsync(viewed);
        }

        if (TagsText.Stale(_photos.Query, _photos.Found is not null))
        {
            await ShowAsync(_query);
        }
    }

    // ---- a group, and one photo ----

    /// <summary>
    /// One photo is opened. The photos of a small group are spread out around it, and those of a large one,
    /// or where there is not the room for that, are in a strip under the map. Chosen again, it is closed.
    /// </summary>
    private async Task ChooseAsync(MapGroup group)
    {
        switch (_choice.Choose(group.Id, OpenGroup?.Id))
        {
            case MapChosen.Nothing:
                return;
            case MapChosen.Close:
                _opening.End();
                CloseGroup();
                return;
        }

        var turn = _opening.Begin(_leaving.Token);
        Said.Text = "";
        try
        {
            var pages = await _photos.OpenAsync(group, turn.Token);
            if (turn.IsLatest && !Viewer.IsOpen)
            {
                await OpenAsync(group, new PhotoList(pages, Place.Text));
            }
        }
        catch (OperationCanceledException)
        {
            // Another was chosen, or the screen is going.
        }
        catch (NeonSiftApiException ex)
        {
            Live.Say(Said, ex.Message);
        }
        catch (Exception ex) when (Retries.IsPassing(ex))
        {
            _backend.Note("A group of the map could not be opened", ex);
            Live.Say(Said, MapText.GroupNotOpened);
        }
        catch (Exception ex)
        {
            _backend.Report("A group of the map could not be opened", ex);
            Live.Say(Said, $"{MapText.GroupNotOpened} {Backend.SeeLog}");
        }
    }

    private async Task OpenAsync(MapGroup group, PhotoList list)
    {
        switch (MapWeb.Opening(list.Count))
        {
            case MapOpening.Gone:
                Live.Say(Said, MapText.GroupGone);
                await _photos.RenewAsync();
                break;

            case MapOpening.Photo:
                View(list, 0, _ => Map.FocusOn(group));     // whatever is open stays, to come back to
                break;

            default:
                await ShowGroupAsync(group, list, 0, choose: false, keyboard: true);
                break;
        }
    }

    /// <summary>The group whose photos are spread out on the map, or in the strip.</summary>
    private MapGroup? OpenGroup => Map.WebOf ?? Strip.Group;

    /// <param name="at">The photo to begin at.</param>
    /// <param name="choose">Whether that photo is to be pointed out, in a strip.</param>
    /// <param name="keyboard">Whether it gets the keyboard.</param>
    private async Task ShowGroupAsync(MapGroup group, PhotoList list, int at, bool choose, bool keyboard)
    {
        _shown = list.Count;
        if (list.Count <= MapWeb.Most && Spread(group, list))
        {
            if (keyboard)
            {
                Map.FocusWeb(at);
            }

            return;
        }

        Map.CloseWeb();
        _list = list;
        Strip.Open(_backend, group, list);
        OfferCloser();
        Map.PointOut(null);
        Map.KeepInView(group);
        if (keyboard)
        {
            await Strip.FocusAsync(at, choose);
        }
        else if (choose)
        {
            Strip.Choose(at);
        }
    }

    private void OfferCloser()
    {
        if (Strip.Group is { } group)
        {
            Strip.OfferCloser(Map.CanGoCloser(group));
        }
    }

    private bool Spread(MapGroup group, PhotoList list)
    {
        if (Question.Visibility == Visibility.Visible)
        {
            return false;       // it is in the middle of the map, where the web would be
        }

        CloseStrip();       // first, as it takes room from the map
        Below.UpdateLayout();
        if (!Map.Spread(group, list.Pages))
        {
            return false;
        }

        _list = list;
        return true;
    }

    /// <summary>Closes what is open of a group, and leaves the keyboard on the group if it was there.</summary>
    private void CloseGroup()
    {
        Map.CloseWeb();
        if (Strip.Group is { } group)
        {
            var keyboard = Strip.HasKeyboard;       // else it stays where it is: in the search box, say
            CloseStrip();
            if (keyboard)
            {
                Map.FocusOn(group);
            }
        }
    }

    private void CloseStrip()
    {
        Strip.Close();
        Map.PointOut(null);
        Map.KeepInView(null);
    }

    // Photos were added to the group that is open, or taken from it, or have their thumbnail now.
    private async Task RenewGroupAsync()
    {
        if (_list is not { } list || OpenGroup is not { } group)
        {
            return;
        }

        var on = (Map.WebKeyboard ?? Strip.Chosen?.Asset)?.AssetId;       // asked first: the strip forgets it when there are more photos
        await list.Pages.RefreshAsync();
        if (_list != list || OpenGroup?.Id != group.Id)
        {
            return;     // closed meanwhile, or another is open
        }

        if (list.Count == 0)
        {
            CloseGroup();
            return;
        }

        var crosses = MapWeb.Crosses(_shown, list.Count);
        if (crosses && Viewer.IsOpen)
        {
            return;     // when that is closed (BackToGroup): there is no map to lay it out on now
        }

        var keyboard = Map.WebKeyboard is not null || Strip.HasKeyboard;
        if (!crosses && Strip.Group is not null)
        {
            Strip.Point();
        }
        else if (crosses || !Map.Spread(group, list.Pages))     // one photo more may also be too many for the window
        {
            var at = PlaceOf(list, on);
            await ShowGroupAsync(group, list, at ?? 0, choose: at is not null, keyboard);
        }
    }

    // Among the first hundred, which a group that is a web or was one has no more than: others keep their place.
    private static int? PlaceOf(PhotoList list, long? photo) =>
        photo is null ? null : Enumerable.Range(0, Math.Min(list.Count, PhotoPages.PageSize)).Cast<int?>().FirstOrDefault(index => list.Pages.At(index!.Value).Asset?.AssetId == photo);

    // From a photo that was opened out of a group: to that photo, or the one last looked at.
    private void BackToGroup(int last)
    {
        Watch(BackAsync(), "The photos of a group could not be shown again");

        async Task BackAsync()
        {
            last = _list is null ? last : PlaceOf(_list, Viewer.LastShown) ?? last;
            if (_list is { } list && OpenGroup is { } group && MapWeb.Crosses(_shown, list.Count))
            {
                await ShowGroupAsync(group, list, last, choose: true, keyboard: true);
            }
            else if (Strip.Group is not null)
            {
                await Strip.FocusAsync(last, choose: true);
            }
            else
            {
                Map.FocusWeb(last);
            }
        }
    }

    /// <param name="back">Puts the keyboard back where the photo was opened from, given the place of the one last shown.</param>
    private void View(PhotoList? list, int index, Action<int> back)
    {
        if (list is null || Viewer.IsOpen)
        {
            return;
        }

        _back = back;
        Behind(Visibility.Collapsed);
        Viewer.Open(_backend, _files, list, index);
    }

    // What the viewer covers is taken away while it is open, so neither Tab nor a screen reader wanders into it.
    private void Behind(Visibility visibility) => (Bar.Visibility, Below.Visibility) = (visibility, visibility);

    // ---- keys ----

    /// <summary>Ctrl+F, which the window hears for whichever screen is shown.</summary>
    internal void FocusSearch()
    {
        if (!Viewer.IsOpen)
        {
            Bar.FocusBox();
        }
    }

    private static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    // Alt+Left and Alt+Right, heard here on the way down: the map and the viewer take the arrows for themselves.
    private void OnAnyKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is not (VirtualKey.Left or VirtualKey.Right) || !Down(VirtualKey.Menu) || Down(VirtualKey.Control) || Down(VirtualKey.Shift))
        {
            return;
        }

        if (e.Key == VirtualKey.Left)
        {
            Back();
        }
        else
        {
            Forward();
        }

        e.Handled = true;
    }

    // Esc closes the strip. In the map it means something else first: out of a web, or off a marker.
    private void OnBelowKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && Strip.Group is not null)
        {
            CloseGroup();
            e.Handled = true;
        }
    }

    private void OnAnyCharacter(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        if (e.Character == '/' && !Viewer.IsOpen && FocusManager.GetFocusedElement(XamlRoot) is not (TextBox or CalendarDatePicker or CalendarView))
        {
            Bar.FocusBox();
            e.Handled = true;
        }
    }

    private void OnAnyPress(object sender, PointerRoutedEventArgs e)
    {
        var buttons = e.GetCurrentPoint(null).Properties;
        if (buttons.IsXButton1Pressed)
        {
            Back();
            e.Handled = true;
        }
        else if (buttons.IsXButton2Pressed)
        {
            Forward();
            e.Handled = true;
        }
    }

    private static Visibility Visible(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
}
