using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using NeonSift.Contracts;
using NeonSift.Presentation;
using NeonSift.WindowsApp.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;

namespace NeonSift.WindowsApp;

/// <summary>
/// The library: a search or a folder chosen, its photos in the grid, one of them opened large.
/// A folder chosen in the tree is one of the search's filters, so the two always agree.
/// What is fetched when, what is tried again, how things are worded and what is selected are
/// in <c>NeonSift.Presentation</c>, where they are tested; this draws them and takes the
/// mouse and the keyboard.
/// <para>
/// A plain click or Enter opens a photo. Selecting is the tick on a photo, Ctrl or Shift with
/// a click, Space, Shift with the arrows, and Ctrl+A.
/// </para>
/// </summary>
public sealed partial class LibraryPage : UserControl, IPhotoGrid
{
    private readonly Backend _backend;
    private readonly PhotoFiles _files;
    private readonly Latest _showing = new();
    private readonly HashSet<PhotoCell> _cells = [];

    // What each line of the tree shows the photos of. The nodes are kept alive by being here.
    private readonly Dictionary<TreeViewNode, PhotoFilter> _folders = [];
    private readonly Dictionary<long, TreeViewNode> _roots = [];
    private readonly Action _onContent;
    private readonly Action _onStatus;
    private readonly SearchCatchUp _catchUp = new();
    private PhotoList? _list;
    private readonly SearchHistory _history;
    private readonly Latest _placing = new();
    private readonly PhotoStretcher _stretcher;
    private readonly TreeViewNode _all;
    private IReadOnlyList<RootInfo> _rootInfos = [];
    private SearchQuery _query;
    private SearchQuery _shown = SearchQuery.None;      // what the photos on screen are of; _query is ahead of it while an answer is waited for
    private SearchResponse? _found;         // what the search on screen came back with
    private HashSet<long> _byName = [];     // the photos of it that a name found
    private string? _searching;             // what to say while a search is waited for
    private int? _current;          // the photo the keyboard is on
    private long? _from;            // the photo a stretch made with Shift begins at when nothing was ticked: the one the keyboard was on
    private int? _menuAt;
    private GridLead? _lead;        // where the button in the message goes
    private readonly KeyboardMoves _moves = new();          // arrow keys pressed whose move of the keyboard has not arrived yet
    private bool _refreshing;
    private bool _refreshAgain;
    private bool _listingRoots;
    private bool _listAgain;
    private readonly Dictionary<TreeViewNode, Task> _opening = [];
    private AlbumInfo? _album;      // the album this screen shows the photos of, when it is one's
    private readonly PlacePhotos? _place;       // the photos of the map it shows, when it is opened over that

    /// <param name="resume">
    /// The searches of the screen this one takes the place of, when the engine started again:
    /// the person is where they were, with Back and Forward as they were. A new engine has the
    /// same catalog, so the search means the same.
    /// </param>
    /// <param name="album">
    /// An album, when this screen shows the photos of one: everything asked of the engine is
    /// asked within it (<see cref="AlbumPhotos.In"/>), the folders are not shown, and there is
    /// a way back to the albums.
    /// </param>
    /// <param name="place">
    /// Photos of the map, when this screen shows those: these and no others, so there is no search and no
    /// filter here, and there is a way back to the map.
    /// </param>
    internal LibraryPage(Backend backend, SearchHistory? resume = null, AlbumInfo? album = null, PlacePhotos? place = null)
    {
        _backend = backend;
        _album = album;
        _place = place;
        _history = resume ?? new SearchHistory();
        _query = place?.Query ?? _history.Current;
        _files = new PhotoFiles(backend);
        InitializeComponent();

        // Also when a photo handled the press itself: a click is not a move by the arrow key pressed before it.
        Photos.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => _moves.Forget()), handledEventsToo: true);

        _stretcher = new PhotoStretcher(Selection);
        Selection.Changed += ShowChosen;
        Split.Dragged += (_, by) =>
            TreeColumn.Width = new GridLength(Math.Clamp(TreeColumn.ActualWidth + by, 140, Math.Max(140, Root.ActualWidth - 260)));
        Viewer.Closed += index =>
        {
            Behind(Visibility.Visible);
            _ = FocusAsync(index);
        };

        // The identical files cover the library as an open photo does, and what they cover is taken away likewise.
        Bar.DuplicatesAsked += () =>
        {
            Behind(Visibility.Collapsed);
            Duplicates.Open(_backend, _files);
        };
        Duplicates.Closed += () =>
        {
            Behind(Visibility.Visible);
            Bar.FocusDuplicates();
        };

        // Look-alikes of a photo, within whatever filters are already chosen.
        Viewer.SimilarAsked += FindSimilar;
        Viewer.NearAsked += photo => NearAsked?.Invoke(photo);
        Viewer.AlbumAsked += photo => _ = AddToAlbumAsync(new PhotoTargets(new (long, AssetInfo?)[] { (photo.AssetId, photo) }, FromTheStart: false, Asked: 1), said => Viewer.SayOf(photo, said));
        Viewer.TagsAsked += photo => _ = EditTagsAsync(new PhotoTargets(new (long, AssetInfo?)[] { (photo.AssetId, photo) }, FromTheStart: false, Asked: 1), said => Viewer.SayOf(photo, said), photo);
        Bar.ManageTagsAsked += () => _ = ManageTagsAsync();
        if (album is not null || place is not null)
        {
            // The folders an album's photos are in are not a way through it, and are not a filter in it.
            (Folders.Visibility, Split.Visibility) = (Visibility.Collapsed, Visibility.Collapsed);
            (TreeColumn.MinWidth, TreeColumn.Width) = (0, new GridLength(0));
            LeaveAlbum.Visibility = Visibility.Visible;
            Header.Padding = new Thickness(8, 8, 16, 8);
            Photos.Margin = new Thickness(8, 0, 0, 0);
        }

        if (album is not null)
        {
            (AlbumMenu.Visibility, TakeOutChosen.Visibility, MenuTakeOut.Visibility) = (Visibility.Visible, Visibility.Visible, Visibility.Visible);
            Bar.ForAlbum();
        }
        else if (place is not null)
        {
            Bar.Visibility = Visibility.Collapsed;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(LeaveAlbum, MapText.BackToMap);
            ToolTipService.SetToolTip(LeaveAlbum, MapText.BackToMap);
        }

        Bar.Start(backend);
        Bar.Changed += Go;
        Bar.BackAsked += Back;
        Bar.ForwardAsked += Forward;
        Bar.FolderAsked += () => Folders.Focus(FocusState.Keyboard);       // a folder is chosen in the tree

        // Also when a control under the mouse took the press for itself, as the photos and the tree do.
        Root.AddHandler(PointerPressedEvent, new PointerEventHandler(OnAnyPress), handledEventsToo: true);
        Root.AddHandler(CharacterReceivedEvent, new Windows.Foundation.TypedEventHandler<UIElement, CharacterReceivedRoutedEventArgs>(OnAnyCharacter), handledEventsToo: false);

        // Raised on another thread, and for as long as the app runs: this screen listens only while it is shown.
        _onContent = () => DispatcherQueue.TryEnqueue(OnContent);
        _onStatus = () => DispatcherQueue.TryEnqueue(OnStatus);
        (MoreText.Text, MoreAgain.Content) = (SearchText.MoreReady, SearchText.SearchAgain);
        Loaded += (_, _) =>
        {
            backend.Library.ContentChanged += _onContent;
            backend.Library.StatusChanged += _onStatus;
            backend.Library.Start();
        };
        Unloaded += (_, _) =>
        {
            backend.Library.ContentChanged -= _onContent;
            backend.Library.StatusChanged -= _onStatus;
            _showing.End();
            _placing.End();
            _stretcher.End();
            Viewer.Close();
        };

        Folders.RootNodes.Add(_all = Node(LibraryText.AllPhotos, PhotoFilter.None, mayHoldMore: false));
        if (SearchBox.OpensOnAllPhotos(_query))
        {
            Folders.SelectedNode = _all;
        }

        // Otherwise the search this screen takes up is in a folder or on a drive. Choosing "All
        // photos" would be the person leaving it; the tree goes to the place once the folders are listed.
        Bar.Show(_query, _history.CanGoBack, _history.CanGoForward);
        _ = ShowAsync(_query);
        _ = ListRootsAsync();
    }

    Backend IPhotoGrid.Backend => _backend;

    /// <summary>The searches made here, for the screen that takes this one's place when the engine starts again.</summary>
    internal SearchHistory History => _history;

    /// <summary>The person asked for a part of Settings from a message here.</summary>
    internal event Action<SettingsPart>? SettingsAsked;

    /// <summary>The album shown, when this screen is one's.</summary>
    internal AlbumInfo? Album => _album;

    /// <summary>The person asked for the map around a photo.</summary>
    internal event Action<AssetInfo>? NearAsked;

    /// <summary>The person asked for look-alikes of a photo of the map: a search, which is the map's to make.</summary>
    internal event Action<AssetInfo>? SimilarAsked;

    /// <summary>The tags of photos of the map changed.</summary>
    internal event Action? TagsEdited;

    /// <summary>The person asked to go back to the albums, or to the map.</summary>
    internal event Action? LeaveAsked;

    /// <summary>The person asked to rename the album shown, or to delete it.</summary>
    internal event Action<AlbumInfo>? RenameAsked;

    internal event Action<AlbumInfo>? DeleteAsked;

    /// <summary>The album shown has another name now.</summary>
    internal void Renamed(AlbumInfo album)
    {
        _album = album;
        Place.Text = HeadingOf(_shown);
        ToolTipService.SetToolTip(Place, album.Name);       // a long name is cut short in the heading
    }

    /// <summary>
    /// The screen is come back to: photos may have been put in the album from Photos
    /// meanwhile, which nothing reports. A list is brought up to date where it is; what a
    /// search found is searched for again.
    /// </summary>
    internal void Renew()
    {
        if (_list is { Pages.IsFound: true } || _list is null)
        {
            _ = ShowAsync(_query);
        }
        else
        {
            OnContent();
        }
    }

    /// <summary>The search made on the map meanwhile, which this screen takes up: it is one search, looked at in two ways.</summary>
    internal void Take(SearchQuery query)
    {
        if (!query.IsSameAs(_history.Current))
        {
            Viewer.Close();
            Duplicates.Close();
            Go(new SearchChange(query));
        }
    }

    internal void FocusFolders() => Folders.Focus(FocusState.Programmatic);

    internal void TakeKeyboard() => (LeaveAlbum.Visibility == Visibility.Visible ? LeaveAlbum : (Control)Photos).Focus(FocusState.Programmatic);

    private string HeadingOf(SearchQuery query) =>
        _place is { } place ? place.Heading : _album is { } album ? AlbumsText.Heading(album.Name, query, _rootInfos) : LibraryText.Heading(query, _rootInfos);

    public PhotoSelection Selection { get; } = new();

    /// <summary>The cells on screen, for measuring.</summary>
    internal IReadOnlyCollection<PhotoCell> Cells => _cells;

    internal ItemsView Grid => Photos;

    void IPhotoGrid.Entered(PhotoCell cell) => _cells.Add(cell);

    void IPhotoGrid.Left(PhotoCell cell) => _cells.Remove(cell);

    void IPhotoGrid.Ticked(int index) => ToggleAt(index);

    bool IPhotoGrid.FoundByName(long assetId) => _byName.Contains(assetId);

    /// <summary>Selects the photo in a place, or unselects it. A place whose photo has not arrived holds nothing to select yet.</summary>
    internal void ToggleAt(int index)
    {
        if (PhotoAt(index) is { } photo)
        {
            Selection.Toggle(photo);
            _from = photo.AssetId;
        }
    }

    /// <summary>Selects from the photo last ticked to the one in a place, as Shift with a click does.</summary>
    internal Task ExtendToAsync(int at) => ExtendAsync(at, keep: false);

    private AssetInfo? PhotoAt(int? index) => index is { } at && _list is { } list && at < list.Count ? list.Pages.At(at).Asset : null;

    /// <summary>
    /// Selects from the photo last ticked to the one in a place. Which photos those are is
    /// asked of the list, and of the engine where the list has not fetched them: the selection
    /// holds photos, not places. Nothing may leave this: it is not awaited.
    /// </summary>
    private async Task ExtendAsync(int at, bool keep)
    {
        if (_list is not { } list || at >= list.Count)
        {
            return;
        }

        try
        {
            // Shift with End lands on a photo whose page may not be here yet. Never fails: a page is tried until it comes.
            await list.Pages.NeedAsync(at);
            if (list != _list || list.Pages.At(at).Asset is not { } to)
            {
                return;
            }

            switch (await _stretcher.ToAsync(list.Pages, to, _from, keep, _backend.Closing))
            {
                case StretchOutcome.AnchorGone:
                    Said.Text = LibraryText.StretchBeginGone;
                    break;
                case StretchOutcome.Gone:
                    Said.Text = LibraryText.StretchEndGone;
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            // Asked again, another list is shown, or the window is closing.
        }
        catch (ListChangedException)
        {
            Said.Text = LibraryText.StretchListChanged;
        }
        catch (Exception ex) when (Retries.IsPassing(ex))
        {
            _backend.Note("The photos from one photo to another could not be asked for", ex);
            Said.Text = "Those photos could not be selected. Try again.";
        }
        catch (Exception ex)
        {
            _backend.Report("The photos from one photo to another could not be selected", ex);
            Said.Text = $"Those photos could not be selected. {Backend.SeeLog}";
        }
    }

    // ---- the folders ----

    private TreeViewNode Node(string name, PhotoFilter filter, bool mayHoldMore)
    {
        var node = new TreeViewNode { Content = name, HasUnrealizedChildren = mayHoldMore };
        _folders[node] = filter;
        return node;
    }

    /// <summary>The watched folders, under "All photos". Asked for again whenever the library changes: a drive comes or goes, a folder is added.</summary>
    private async Task ListRootsAsync()
    {
        if (_listingRoots)
        {
            _listAgain = true;      // what changed meanwhile is not in the answer being waited for
            return;
        }

        _listingRoots = true;
        try
        {
            IReadOnlyList<RootInfo> roots;
            for (var failures = 1; ; failures++)
            {
                try
                {
                    roots = await _backend.Client.GetRootsAsync(_backend.Closing);
                    break;
                }
                catch (Exception ex) when (Retries.IsPassing(ex, _backend.Closing))
                {
                    _backend.Note($"The watched folders could not be listed (try {failures})", ex);
                }

                await Task.Delay(Retries.PauseAfter(failures), _backend.Closing);
            }

            var first = _rootInfos.Count == 0;
            _rootInfos = roots;
            foreach (var root in roots)
            {
                var name = LibraryText.Root(root);
                if (!_roots.TryGetValue(root.RootId, out var node))
                {
                    _roots[root.RootId] = node = Node(name, LibraryText.In(root), mayHoldMore: true);
                    Folders.RootNodes.Add(node);
                }
                else if (node.Content as string != name)
                {
                    node.Content = name;        // its drive came or went
                }
            }

            foreach (var gone in _roots.Keys.Except(roots.Select(root => root.RootId)).ToList())
            {
                var node = _roots[gone];
                _roots.Remove(gone);
                Forget(node);
                Folders.RootNodes.Remove(node);
            }

            foreach (var node in _roots.Values.ToList())
            {
                await RenewAsync(node);
            }

            if (first && roots.Count > 0)
            {
                // The search may name a place that the tree could not show until now.
                Place.Text = HeadingOf(_shown);
                _ = PlaceInTreeAsync(_query.Filter);
            }
        }
        catch (OperationCanceledException)
        {
            // The window is closing.
        }
        catch (Exception ex)
        {
            // The tree stays as it was; the next change in the library lists it again.
            _backend.Report("The folders could not be listed", ex);
        }
        finally
        {
            _listingRoots = false;
            if (_listAgain)
            {
                _listAgain = false;
                if (!_backend.Closing.IsCancellationRequested)
                {
                    _ = ListRootsAsync();
                }
            }
        }
    }

    /// <summary>
    /// Brings a folder that was opened before up to date with what a scan found or lost inside
    /// it. An open one gets its new folders and loses its gone ones, and what stays keeps what
    /// is open and selected inside it. A closed one forgets what it held and asks when it is
    /// opened again. The changes themselves are <see cref="FolderChanges"/>, which is tested.
    /// </summary>
    // shortcut: one folder after the other, and the whole tree before anything that changed
    // meanwhile is looked at (_listAgain). With many folders open on a slow drive the tree
    // follows a scan late. Asking for all of them at once would be quicker and harder to follow.
    private async Task RenewAsync(TreeViewNode node)
    {
        if (node.HasUnrealizedChildren || _opening.ContainsKey(node) || !_folders.TryGetValue(node, out var folder))
        {
            return;     // never opened, or being opened now: it gets the folders of now anyway
        }

        if (!node.IsExpanded && !Holds(node, Folders.SelectedNode))
        {
            foreach (var inside in node.Children)
            {
                Forget(inside);
            }

            node.Children.Clear();
            node.HasUnrealizedChildren = true;
            return;
        }

        IReadOnlyList<string> now;
        try
        {
            now = await _backend.Client.GetSubfoldersAsync(folder.Volumes[0], folder.Folder, _backend.Closing);
        }
        catch (Exception ex) when (Retries.IsPassing(ex, _backend.Closing))
        {
            // Left as it is: the next change in the library asks again.
            _backend.Note("The folders inside a folder could not be listed", ex);
            return;
        }

        if (!_folders.ContainsKey(node) || node.HasUnrealizedChildren || _opening.ContainsKey(node))
        {
            return;     // taken away while the answer was on its way, or closed and opened again, which lists it itself
        }

        var (gone, added) = FolderChanges.Between(node.Children.Select(inside => inside.Content as string ?? "").ToArray(), now);
        foreach (var name in gone)
        {
            var inside = node.Children.First(inside => inside.Content as string == name);
            if (Holds(inside, Folders.SelectedNode))
            {
                Folders.SelectedNode = node;        // what was shown is gone: the folder it was in is shown
            }

            Forget(inside);
            node.Children.Remove(inside);
        }

        foreach (var (at, name) in added)
        {
            node.Children.Insert(at, Node(name, LibraryText.Inside(folder, name), mayHoldMore: true));
        }

        foreach (var inside in node.Children.ToList())
        {
            await RenewAsync(inside);
        }
    }

    /// <summary>Whether a folder is another one or somewhere inside it.</summary>
    private static bool Holds(TreeViewNode node, TreeViewNode? other)
    {
        for (var at = other; at is not null; at = at.Parent)
        {
            if (at == node)
            {
                return true;
            }
        }

        return false;
    }

    private void Forget(TreeViewNode node)
    {
        _folders.Remove(node);
        foreach (var inside in node.Children)
        {
            Forget(inside);
        }
    }

    // A level at a time: a library can have thousands of folders.
    private void OnExpanding(TreeView sender, TreeViewExpandingEventArgs args)
    {
        if (args.Node.HasUnrealizedChildren)
        {
            _ = ListInsideAsync(args.Node);
        }
    }

    /// <summary>Lists the folders inside one, once however many ask at the same time: the person opening it, and a search that names a folder below it.</summary>
    private Task ListInsideAsync(TreeViewNode node)
    {
        if (_opening.TryGetValue(node, out var listing))
        {
            return listing;
        }

        if (!node.HasUnrealizedChildren || !_folders.TryGetValue(node, out var folder))
        {
            return Task.CompletedTask;
        }

        node.HasUnrealizedChildren = false;
        return _opening[node] = ListAsync();

        async Task ListAsync()
        {
            try
            {
                foreach (var name in await _backend.Client.GetSubfoldersAsync(folder.Volumes[0], folder.Folder, _backend.Closing))
                {
                    node.Children.Add(Node(name, LibraryText.Inside(folder, name), mayHoldMore: true));
                }
            }
            catch (Exception ex) when (Retries.IsPassing(ex, _backend.Closing))
            {
                // Opening it again asks again.
                _backend.Note("The folders inside a folder could not be listed", ex);
                node.HasUnrealizedChildren = true;
                node.IsExpanded = false;
            }
            catch (OperationCanceledException)
            {
                // The window is closing.
            }
            catch (Exception ex)
            {
                // Closed again, so that it does not look like a folder with nothing inside.
                _backend.Report("The folders inside a folder could not be shown", ex);
                node.HasUnrealizedChildren = true;
                node.IsExpanded = false;
            }
            finally
            {
                _opening.Remove(node);
            }
        }
    }

    // A folder chosen in the tree is the search's place: its words and its other filters stay.
    private void OnFolderChosen(TreeView sender, TreeViewSelectionChangedEventArgs args)
    {
        if (_place is null && sender.SelectedNode is { } node && _folders.TryGetValue(node, out var folder) && SearchBox.InFolder(_query, folder) is { } there)
        {
            Go(new SearchChange(there));
        }
    }

    /// <summary>
    /// Makes the tree show the place a search is narrowed to, opening the folders on the way
    /// to it: after Back, after a filter was taken off, after a drive was ticked. With several
    /// drives chosen, or a place under no watched folder, nothing in the tree is chosen.
    /// </summary>
    private async Task PlaceInTreeAsync(PhotoFilter filter)
    {
        var turn = _placing.Begin(_backend.Closing);

        // The line chosen may be the place already. A watched folder inside another is in the
        // tree twice, and the line the person chose is the one to stay on.
        if (Folders.SelectedNode is { } chosen && _folders.TryGetValue(chosen, out var at) && SearchBox.IsSamePlace(at, filter))
        {
            return;
        }

        TreeViewNode? node = null;
        if (filter.Volumes.Count == 0)
        {
            node = _all;
        }
        else if (LibraryText.PlaceOf(filter, _rootInfos) is { } place && _roots.TryGetValue(place.Root.RootId, out node))
        {
            foreach (var name in place.Inside)
            {
                await ListInsideAsync(node);
                if (!turn.IsLatest)
                {
                    return;     // another search by now
                }

                node.IsExpanded = true;
                if (node.Children.FirstOrDefault(inside => inside.Content as string == name) is not { } next)
                {
                    node = null;        // gone since, or its folders could not be listed
                    break;
                }

                node = next;
            }
        }

        if (!ReferenceEquals(Folders.SelectedNode, node))
        {
            Folders.SelectedNode = node;
        }
    }

    // ---- the search ----

    // From the search bar, the tree, or a photo to find look-alikes of.
    private void Go(SearchChange change)
    {
        if (_history.Show(change))
        {
            Apply(_history.Current);
        }
        else
        {
            _query = _history.Current;      // the same photos; it may know its photo's name now
            if (change.Reruns)
            {
                _ = ShowAsync(_query);      // Enter: what a search found does not follow the library by itself
            }
        }
    }

    // An open photo is closed, and that is all: the search stays the one the photo was found in.
    private void Back()
    {
        if (Duplicates.IsOpen)
        {
            Duplicates.Close();     // and that is all, as for an open photo
            return;
        }

        if (AlbumPhotos.BackLeaves(_album is not null || _place is not null, Viewer.IsOpen, _history.CanGoBack))
        {
            LeaveAsked?.Invoke();       // nothing before this in the album: back is back to the albums, or to the map
            return;
        }

        Step(Viewer.IsOpen ? null : _history.Back());
    }

    private void Forward()
    {
        if (!Viewer.IsOpen && !Duplicates.IsOpen)
        {
            Step(_history.Forward());
        }
    }

    // Back or Forward. An open photo is closed first, as Back does in today's app.
    private void Step(SearchQuery? to)
    {
        if (Viewer.IsOpen)
        {
            Viewer.Close();
        }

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
        _ = PlaceInTreeAsync(query.Filter);
    }

    private void FindSimilar(AssetInfo photo)
    {
        Viewer.Close();
        if (_place is not null)
        {
            SimilarAsked?.Invoke(photo);
            return;
        }

        Go(new SearchChange(_query with { Text = string.Empty, SimilarTo = LikePhoto.Of(photo) }));
    }

    private void OnClearFilters(object sender, RoutedEventArgs e)
    {
        Go(new SearchChange(_query with { Filter = PhotoFilter.None }));
        Bar.FocusFilters();     // the button that was pressed goes with the message it was in
    }

    /// <summary>Ctrl+F, which the window hears for whichever screen is shown.</summary>
    internal void FocusSearch()
    {
        if (!Viewer.IsOpen && !Duplicates.IsOpen && _place is null)
        {
            Bar.FocusBox();
        }
    }

    // Alt+Left and Alt+Right, heard here on the way down to whatever has the keyboard: the
    // viewer, the photos and the tree each take the arrows for themselves.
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

    // "/" puts the cursor in the search box, as in today's app, unless something is being
    // typed. By the character and not the key, which is another key on other keyboards.
    private void OnAnyCharacter(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        if (e.Character == '/' && !Viewer.IsOpen && !Duplicates.IsOpen && _place is null
            && FocusManager.GetFocusedElement(XamlRoot) is not (TextBox or CalendarDatePicker or CalendarView))
        {
            Bar.FocusBox();
            e.Handled = true;
        }
    }

    // The mouse's own Back and Forward buttons.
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

    // ---- the photos ----

    /// <param name="upToDate">A search asks for every photo that is ready, and waits for it.</param>
    private async Task ShowAsync(SearchQuery query, bool upToDate = false)
    {
        var turn = _showing.Begin(_backend.Closing);
        var heading = HeadingOf(query);
        var asked = AlbumPhotos.In(query, _album?.AlbumId);     // what the engine is asked; the album is not a filter the person sees
        _searching = null;
        try
        {
            PhotoPages pages;
            SearchResponse? found = null;
            if (_place is { } place)
            {
                pages = await place.OpenAsync(turn.Token);
            }
            else if (query.IsActive)
            {
                // What is on screen stays until the answer is in, heading and all, and says
                // that it is being replaced, whatever the library does meanwhile.
                Count.Text = _searching = SearchText.Searching(query);
                found = await _backend.Client.SearchAsync(asked.ToRequest() with { UpToDate = upToDate }, turn.Token);
                pages = PhotoPages.Found(found.Hits.Select(hit => hit.Asset).ToArray(), asked.Narrowed);
            }
            else
            {
                pages = await PhotoPages.OpenAsync(_backend.Client, asked.Narrowed, TimeProvider.System, _backend.Closing, _backend.Note, cancellationToken: turn.Token);
            }

            if (!turn.IsLatest)
            {
                return;     // another search or folder was chosen meanwhile
            }

            Place.Text = heading;
            var list = _list = new PhotoList(pages, heading);
            (_shown, _found, _searching) = (query, found, null);
            Answered(found);
            _byName = found is null ? [] : [.. found.Hits.Where(hit => hit.ByName).Select(hit => hit.Asset.AssetId)];
            pages.CountChanged += () => OnCount(list);
            _stretcher.End();
            Selection.Clear();       // another list: what was selected may not be in it, and "all" was all of that one
            (_current, _from, _menuAt) = (null, null, null);       // places in the list before, and a photo of it
            Photos.ItemsSource = list;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Photos, !pages.IsFound ? "Photos, newest first" : "Photos found, closest first");
            Photos.ScrollView?.ScrollTo(0, 0, new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
            Said.Text = "";
            ShowCount();
        }
        catch (OperationCanceledException)
        {
            // Another search or folder was chosen, or the window is closing.
        }
        catch (NeonSift.Client.NeonSiftApiException ex)
        {
            // The engine answered, and would not search: no model yet, or a photo that cannot be compared.
            if (turn.IsLatest)
            {
                Empty();
                Tell(SearchText.RefusalHeading(ex.Error), SearchText.RefusalText(ex.Error), lead: SearchText.RefusalLead(ex.Error));
            }
        }
        catch (Exception ex) when (Retries.IsPassing(ex))
        {
            _backend.Note(query.IsActive ? "The search could not be run" : "The photos could not be listed", ex);
            if (turn.IsLatest)
            {
                Empty();
                Tell("The engine is not answering", "NeonSift could not reach its engine. It may be starting.", again: true);
            }
        }
        catch (Exception ex)
        {
            // Nothing above expects it. It is in the log, and the person can ask again.
            _backend.Report(query.IsActive ? "The search could not be shown" : "The photos could not be shown", ex);
            if (turn.IsLatest)
            {
                Empty();
                Tell("The photos could not be shown", Backend.SeeLog, again: true);
            }
        }

        void Empty()
        {
            (_list, _found, _searching, _shown) = (null, null, null, query);
            Answered(null);
            _byName = [];
            (_current, _from, _menuAt) = (null, null, null);
            Place.Text = heading;
            Photos.ItemsSource = null;
            Selection.Clear();
            Count.Text = "";
        }
    }

    // What is said is LibraryText.Note's to choose, where it is tested.
    private void ShowCount()
    {
        if (_list is not { } list)
        {
            return;
        }

        var note = LibraryText.Note(_shown, list.Count, _found, _searching);
        if (_place is not null)
        {
            note = PlacePhotos.Note(list.Count);
        }
        else if (_album is not null)
        {
            note = AlbumsText.Note(note, _shown, list.Count, searched: _found is not null);
        }

        Count.Text = note.Count;
        ToolTipService.SetToolTip(Count, note.Count.Length == 0 ? null : note.Count);       // for when there is no room for all of it
        Tell(note.Heading, note.Text, clear: note.OffersClearing, lead: note.Lead);
    }

    private void Tell(string? heading, string? text, bool again = false, bool clear = false, GridLead? lead = null)
    {
        _lead = lead;
        Lead.Content = lead?.Label ?? "";
        Lead.Visibility = lead is null ? Visibility.Collapsed : Visibility.Visible;
        ClearFilters.Visibility = clear ? Visibility.Visible : Visibility.Collapsed;
        Message.Visibility = heading is null ? Visibility.Collapsed : Visibility.Visible;
        Photos.Visibility = heading is null ? Visibility.Visible : Visibility.Collapsed;
        MessageHeading.Text = heading ?? "";
        MessageText.Text = text ?? "";
        Again.Visibility = again ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnAgain(object sender, RoutedEventArgs e) => _ = ShowAsync(_query);

    // What a search found stays as it is while more photos become searchable: it is offered again, and not made again by itself.
    private void Answered(SearchResponse? found)
    {
        var offered = _catchUp.Answered(found, _backend.Library.Status);
        ShowMore(say: offered);
    }

    // Not while photos are selected: their buttons need the room, and searching again would let go of them.
    private void ShowMore(bool say = false)
    {
        More.Visibility = _catchUp.IsOffered && Selection.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (say && More.Visibility == Visibility.Visible)
        {
            Live.Say(MoreText, SearchText.MoreReady);
        }
    }

    private void OnStatus()
    {
        if (_catchUp.Take(_backend.Library.Status))
        {
            ShowMore(say: true);
        }
    }

    private async void OnSearchAgain(object sender, RoutedEventArgs e)
    {
        await ShowAsync(_query, upToDate: true);
        if (More.Visibility == Visibility.Collapsed && Photos.Visibility == Visibility.Visible)
        {
            _ = FocusAsync(0);      // the button that had the keyboard is gone
        }
    }

    private void OnLead(object sender, RoutedEventArgs e)
    {
        if (_lead is { } lead)
        {
            SettingsAsked?.Invoke(lead.Part);
        }
    }

    // More photos, or fewer. What is selected stays so: it is photos, not places. "All" is all of the list as it is now.
    private void OnCount(PhotoList list)
    {
        if (list != _list)
        {
            return;
        }

        Selection.Resize(list.Count);
        ShowCount();
    }

    // Photos were added, previews became ready, or a drive came or went.
    private async void OnContent()
    {
        if (_backend.Closing.IsCancellationRequested)
        {
            return;
        }

        _ = ListRootsAsync();
        if (_list is not { } list)
        {
            if (Again.Visibility == Visibility.Visible)
            {
                _ = ShowAsync(_query);      // the engine is back
            }

            return;
        }

        if (_refreshing)
        {
            _refreshAgain = true;
            return;
        }

        _refreshing = true;
        try
        {
            do
            {
                _refreshAgain = false;
                await list.Pages.RefreshAsync();
            }
            while (_refreshAgain && list == _list);
        }
        catch (Exception ex)
        {
            // Nobody awaits this. The photos stay as they were, and the next change asks again.
            _backend.Report("The photos could not be brought up to date", ex);
        }
        finally
        {
            _refreshing = false;
        }
    }

    // ---- selecting ----

    private void ShowChosen()
    {
        foreach (var cell in _cells)
        {
            cell.ShowChoice();
        }

        var count = Selection.Count;
        var chosen = count == 0 ? "" : LibraryText.Selected(count);
        if (chosen != Chosen.Text)
        {
            // Said aloud too: a screen reader does not read a line because its words changed.
            Chosen.Text = chosen;
            FrameworkElementAutomationPeer.FromElement(Chosen)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
        ForChosen.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ShowMore();
        if (count > 0)
        {
            Said.Text = "";
        }
    }

    private static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private static (bool Ctrl, bool Shift) Held() => (Down(VirtualKey.Control), Down(VirtualKey.Shift));

    private static PhotoSlot? SlotAt(object? source)
    {
        for (var at = source as DependencyObject; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            switch (at)
            {
                case PhotoCell { Slot: { } slot }:
                    return slot;
                case ItemContainer { Child: PhotoCell { Slot: { } inside } }:
                    return inside;
            }
        }

        return null;
    }

    // A click, Enter, or a screen reader's "invoke".
    private void OnInvoked(ItemsView sender, ItemsViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is not PhotoSlot slot || slot.Pages != _list?.Pages)
        {
            return;
        }

        // Which of them is PhotoSelection's to say, where it is tested.
        var (ctrl, shift) = Held();
        switch (PhotoSelection.Click(ctrl, shift))
        {
            case PhotoClick.Extend or PhotoClick.ExtendKeeping:
                _ = ExtendAsync(slot.Index, keep: ctrl);
                break;
            case PhotoClick.Toggle:
                ToggleAt(slot.Index);
                break;
            default:
                Open(slot.Index);
                break;
        }
    }

    private void OnGridKey(object sender, KeyRoutedEventArgs e)
    {
        if (_list is not { } list)
        {
            return;
        }

        var (ctrl, shift) = Held();
        switch (e.Key)
        {
            case VirtualKey.Space when _current is { } at:
                ToggleAt(at);
                break;
            case VirtualKey.Enter when _current is { } at:
                Open(at);
                break;
            case VirtualKey.A when ctrl:
                Selection.All(list.Count);
                break;
            case VirtualKey.Escape when Selection.Count > 0:
                Selection.Clear();
                break;
            case VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down or VirtualKey.PageUp or VirtualKey.PageDown or VirtualKey.Home or VirtualKey.End:
                // The grid moves the keyboard to another photo, and OnGridFocus hears where: later, and on a busy
                // machine after the keys were let go. What was held is what was held now.
                _moves.Pressed(ctrl, shift, Environment.TickCount64);
                return;
            case VirtualKey.Shift or VirtualKey.Control or VirtualKey.Menu or VirtualKey.LeftShift or VirtualKey.RightShift
                or VirtualKey.LeftControl or VirtualKey.RightControl or VirtualKey.LeftMenu or VirtualKey.RightMenu:
                return;             // held for the arrow that follows, or still held after it
            default:
                _moves.Forget();    // Tab and the rest: where the keyboard goes next is not an arrow's doing
                return;
        }

        e.Handled = true;
    }

    private void OnGridFocus(object sender, RoutedEventArgs e)
    {
        if (SlotAt(e.OriginalSource) is not { } slot || slot.Pages != _list?.Pages)
        {
            return;
        }

        _current = slot.Index;
        // Whether an arrow key brought it here, and what was held then, is KeyboardMoves' to say, where it is tested.
        var moved = _moves.Arrived(Environment.TickCount64);
        var (ctrl, shift) = moved ?? Held();
        if (!shift)
        {
            _from = slot.Asset?.AssetId;
        }
        else if (moved is not null)
        {
            _ = ExtendAsync(slot.Index, keep: ctrl);
        }
    }

    private void OnSelectAll(object sender, RoutedEventArgs e)
    {
        if (_list is { } list)
        {
            Selection.All(list.Count);
        }
    }

    private void OnSelectNone(object sender, RoutedEventArgs e) => Selection.Clear();

    // ---- what is done with photos ----

    private void OnRightTapped(object sender, RightTappedRoutedEventArgs e) => _menuAt = SlotAt(e.OriginalSource)?.Index;

    /// <summary>The photos a command is for: what is selected, or the photo it was asked on when that one is not.</summary>
    private PhotoTargets Targets(int? at) => Selection.Targets(PhotoAt(at), PhotoFiles.Most);

    private void OnMenuOpening(object? sender, object e)
    {
        _menuAt ??= _current;       // opened from the keyboard
        MenuOpen.IsEnabled = PhotoAt(_menuAt) is not null;
        MenuReveal.IsEnabled = MenuCopy.IsEnabled = MenuAdd.IsEnabled = MenuTakeOut.IsEnabled = MenuTags.IsEnabled = Targets(_menuAt).Asked > 0;
        MenuTakeOut.Text = AlbumsText.RemoveCommand(Targets(_menuAt).Asked);
        MenuSimilar.IsEnabled = _menuAt is { } on && _list?.Pages.At(on).Asset is { } photo && PhotoText.CanBeCompared(photo);
        MenuSelect.Visibility = _menuAt is null ? Visibility.Collapsed : Visibility.Visible;
        MenuSelect.Text = PhotoAt(_menuAt) is { } asked && Selection.IsSelected(asked) ? "Unselect" : "Select";

        // A range without a keyboard: with the mouse alone, or a finger. From the photo last ticked to this one.
        MenuToHere.Visibility = PhotoAt(_menuAt) is { } here && Selection.Anchor is { } anchor && anchor != here.AssetId && Selection.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        MenuNone.IsEnabled = Selection.Count > 0;
    }

    private void OnMenuClosed(object? sender, object e) =>
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _menuAt = null);      // after the command that was chosen

    private void OnMenuOpen(object sender, RoutedEventArgs e)
    {
        if (_menuAt is { } at)
        {
            Open(at);       // the photo the menu was asked on, selected or not
        }
    }

    private void OnMenuSimilar(object sender, RoutedEventArgs e)
    {
        if (_menuAt is { } at && _list is { } list && at < list.Count && list.Pages.At(at).Asset is { } photo)
        {
            FindSimilar(photo);
        }
    }

    private void OnMenuSelect(object sender, RoutedEventArgs e)
    {
        if (_menuAt is { } at)
        {
            ToggleAt(at);
        }
    }

    private void OnMenuToHere(object sender, RoutedEventArgs e)
    {
        if (_menuAt is { } at)
        {
            _ = ExtendAsync(at, keep: true);
        }
    }

    private void OnMenuReveal(object sender, RoutedEventArgs e) => _ = RevealAsync(Targets(_menuAt));

    private void OnMenuCopy(object sender, RoutedEventArgs e) => _ = CopyAsync(Targets(_menuAt));

    private void OnRevealChosen(object sender, RoutedEventArgs e) => _ = RevealAsync(Targets(null));

    private void OnCopyChosen(object sender, RoutedEventArgs e) => _ = CopyAsync(Targets(null));

    // ---- albums ----

    private void OnLeaveAlbum(object sender, RoutedEventArgs e) => LeaveAsked?.Invoke();

    private void OnRenameAlbum(object sender, RoutedEventArgs e)
    {
        if (_album is { } album)
        {
            RenameAsked?.Invoke(album);
        }
    }

    private void OnDeleteAlbum(object sender, RoutedEventArgs e)
    {
        if (_album is { } album)
        {
            DeleteAsked?.Invoke(album);
        }
    }

    /// <summary>The photos an album command is for: all of what is selected, however many.</summary>
    private PhotoTargets AllTargets(int? at) => Selection.Targets(PhotoAt(at), int.MaxValue);

    private void Say(string said) => Live.Say(Said, said);

    private void OnAddChosen(object sender, RoutedEventArgs e) => _ = AddToAlbumAsync(AllTargets(null), Say);

    private void OnMenuAdd(object sender, RoutedEventArgs e) => _ = AddToAlbumAsync(AllTargets(_menuAt), Say);

    private void OnTakeOutChosen(object sender, RoutedEventArgs e) => _ = TakeOutAsync(AllTargets(null), theSelection: true);

    private void OnMenuTakeOut(object sender, RoutedEventArgs e) =>
        _ = TakeOutAsync(AllTargets(_menuAt), AlbumPhotos.WasTheSelection(Selection, PhotoAt(_menuAt)));

    private Task AddToAlbumAsync(PhotoTargets targets, Action<string> say) =>
        AlbumDialogs.AddAsync(XamlRoot, _backend, _list?.Pages, targets, not: _album?.AlbumId, say);

    // ---- tags ----

    private void OnTagChosen(object sender, RoutedEventArgs e) => _ = EditTagsAsync(AllTargets(null), Say);

    private void OnMenuTags(object sender, RoutedEventArgs e) => _ = EditTagsAsync(AllTargets(_menuAt), Say);

    /// <summary>
    /// Shows the tags on photos, to add one or take one off. The selection stays. When the
    /// photos on screen are those of a tag, they are asked for again afterwards: one may have
    /// lost the tag it is shown for. Nothing may leave this: it is not awaited.
    /// </summary>
    /// <param name="viewed">The photo open in the viewer, when it was asked there: its facts are shown anew.</param>
    private Task EditTagsAsync(PhotoTargets targets, Action<string> say, AssetInfo? viewed = null)
    {
        var list = _list;
        return TagDialogs.AskAsync(XamlRoot, _backend, list?.Pages, targets, say, () => AfterTagsAsync(list, viewed));
    }

    /// <summary>Every tag, to rename one or remove it everywhere. A tag removed is taken out of the filters too.</summary>
    private async Task ManageTagsAsync()
    {
        try
        {
            var list = _list;
            var (changed, removed) = await TagDialogs.ManageAsync(XamlRoot, _backend);
            if (!changed)
            {
                return;
            }

            if (_query.Filter.Tags.Intersect(removed).Any())
            {
                Bar.TagsChanged();
                Go(new SearchChange(_query with { Filter = _query.Filter with { Tags = _query.Filter.Tags.Except(removed).ToArray() } }));
                return;
            }

            await AfterTagsAsync(list, Viewer.IsOpen ? Viewer.Shown : null);
        }
        catch (OperationCanceledException)
        {
            // The window is closing.
        }
        catch (Exception ex)
        {
            _backend.Report("The tags could not be shown", ex);
            Say(AlbumsText.Failure(TagsText.ListFailed, Backend.SeeLog));
        }
    }

    // Tags changed: the toolbar names them anew, the open photo lists its own anew, and photos shown for a tag are asked for again.
    private async Task AfterTagsAsync(PhotoList? list, AssetInfo? viewed)
    {
        Bar.TagsChanged();
        TagsEdited?.Invoke();
        if (viewed is not null)
        {
            await Viewer.TagsChangedAsync(viewed);
        }

        if (list is null || list != _list || !TagsText.Stale(_shown, list.Pages.IsFound))
        {
            return;
        }

        if (list.Pages.IsFound)
        {
            await ShowAsync(_query);        // what a search found is not brought up to date: it is searched for again
        }
        else
        {
            await list.Pages.RefreshAsync();
        }
    }

    /// <summary>Takes photos out of the album shown. They stay in the library; the list is asked for again, without them.</summary>
    /// <param name="theSelection">Whether the photos are the selection, which then goes; not one photo beside it.</param>
    private async Task TakeOutAsync(PhotoTargets targets, bool theSelection)
    {
        if (_album is not { } album || _list is not { } list || targets.Asked == 0)
        {
            return;
        }

        try
        {
            Said.Text = AlbumsText.TakingOut;
            var ids = await AlbumPhotos.IdsAsync(list.Pages, targets, _backend.Closing);
            if (ids.Count == 0)
            {
                Said.Text = "";
                return;
            }

            var change = await AlbumPhotos.RemoveAsync(_backend.Client, album.AlbumId, ids, _backend.Closing);
            if (change.Album is { } now && _album?.AlbumId == now.AlbumId)
            {
                _album = now;       // its count and cover, for what is said when it is deleted
            }

            if (theSelection)
            {
                Selection.Clear();
            }

            if (list == _list)
            {
                if (list.Pages.IsFound)
                {
                    await ShowAsync(_query);        // what a search found is not brought up to date: it is searched for again
                }
                else
                {
                    await list.Pages.RefreshAsync();
                }
            }

            Say(AlbumsText.Removed(change, album.Name));

            // The button pressed went with the selection. With no photo left there is no grid either.
            (Photos.Visibility == Visibility.Visible ? (Control)Photos : LeaveAlbum).Focus(FocusState.Programmatic);
        }
        catch (OperationCanceledException)
        {
            // The window is closing.
        }
        catch (ListChangedException)
        {
            Said.Text = LibraryText.StretchListChanged;
        }
        catch (Exception ex) when (ex is NeonSift.Client.NeonSiftApiException || Retries.IsPassing(ex))
        {
            _backend.Note("Photos could not be taken out of an album", ex);
            Say(AlbumsText.Failure(AlbumsText.TakeOutFailed, null));
        }
        catch (Exception ex)
        {
            _backend.Report("Photos could not be taken out of an album", ex);
            Say(AlbumsText.Failure(AlbumsText.TakeOutFailed, Backend.SeeLog));
        }
    }

    // The photos a command is for, with what the command needs to know of each.
    private Task<List<AssetInfo>> AssetsAsync(PhotoTargets targets, int most) =>
        SelectedPhotos.ReadAsync(_backend.Client, _list?.Pages, Selection, targets, most, _backend.Closing);

    private async Task RevealAsync(PhotoTargets targets)
    {
        try
        {
            // Explorer shows one file; of several it is the first.
            if (await AssetsAsync(targets, most: 1) is [var asset])
            {
                Said.Text = await _files.RevealAsync(asset, _backend.Closing) ?? "";
            }
        }
        catch (OperationCanceledException)
        {
            // The window is closing.
        }
        catch (Exception ex)
        {
            _backend.Report("A photo could not be shown in Explorer", ex);
            Said.Text = $"That did not work. {Backend.SeeLog}";
        }
    }

    private async Task CopyAsync(PhotoTargets targets)
    {
        try
        {
            Said.Text = "Copying…";
            Said.Text = await _files.CopyAsync(await AssetsAsync(targets, PhotoFiles.Most), targets.Asked, _backend.Closing);
        }
        catch (OperationCanceledException)
        {
            // The window is closing.
        }
        catch (Exception ex)
        {
            _backend.Report("Photos could not be copied", ex);
            Said.Text = $"The photos could not be copied. {Backend.SeeLog}";
        }
    }

    // Dragging photos out, to a folder or another program. Always a copy: the photos stay where they are.
    private async void OnDragStarting(UIElement sender, DragStartingEventArgs args)
    {
        if (SlotAt(sender) is not { } dragged)
        {
            args.Cancel = true;
            return;
        }

        args.Data.RequestedOperation = DataPackageOperation.Copy;
        args.AllowedOperations = DataPackageOperation.Copy;
        var deferral = args.GetDeferral();
        try
        {
            // The whole selection when the dragged photo is part of it, as in Explorer.
            var files = await _files.FilesAsync(await AssetsAsync(Targets(dragged.Index), PhotoFiles.Most), _backend.Closing);
            if (files.Count == 0)
            {
                args.Cancel = true;
                return;
            }

            args.Data.SetStorageItems(files, readOnly: true);
        }
        catch (Exception ex)
        {
            _backend.Note("Photos could not be dragged out", ex);
            args.Cancel = true;
        }
        finally
        {
            deferral.Complete();
        }
    }

    // ---- one photo ----

    internal void Open(int index)
    {
        if (_list is { } list && index < list.Count)
        {
            _current = index;
            Behind(Visibility.Collapsed);
            Viewer.Open(_backend, _files, list, index);
        }
    }

    // What the viewer covers, the search bar too, is taken away while it is open, so neither Tab nor a screen reader
    // wanders into photos nobody can see. The grid keeps its place: it is shown again as it was.
    private void Behind(Visibility visibility)
    {
        (Folders.Visibility, Split.Visibility, Shown.Visibility) = (visibility, visibility, visibility);
        Bar.Visibility = _place is null ? visibility : Visibility.Collapsed;
    }

    /// <summary>
    /// Scrolls a photo into view. The first one by going to the top: asked to bring the first photo into view
    /// from the very end of a long list, the grid never finishes laying itself out and the window stops answering.
    /// </summary>
    internal void Bring(int index)
    {
        if (index == 0 && Photos.ScrollView is { } scroll)
        {
            scroll.ScrollTo(0, 0, new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
        }
        else
        {
            Photos.StartBringItemIntoView(index, new BringIntoViewOptions { AnimationDesired = false });
        }
    }

    /// <summary>Puts the keyboard on a photo, bringing it into view first: back from the viewer to where the person is now.</summary>
    private async Task FocusAsync(int index)
    {
        if (_list is not { } list || index >= list.Count)
        {
            return;
        }

        Bring(index);
        for (var tries = 0; tries < 20; tries++)
        {
            if (_cells.FirstOrDefault(cell => cell.Slot?.Index == index && cell.Slot.Pages == list.Pages)?.Container is { } container)
            {
                container.Focus(FocusState.Programmatic);
                return;
            }

            await Task.Delay(25);       // the grid has not laid it out yet
        }

        Photos.Focus(FocusState.Programmatic);
    }
}
