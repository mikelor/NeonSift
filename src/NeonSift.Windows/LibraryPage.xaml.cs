using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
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
/// Browsing: a folder chosen in the tree, its photos in the grid, one of them opened large.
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
    private PhotoList? _list;
    private (PhotoFilter Filter, string Name) _asked = (PhotoFilter.None, LibraryText.AllPhotos);
    private int? _current;          // the photo the keyboard is on
    private int? _from;             // where a stretch made with Shift begins when nothing was ticked
    private int? _menuAt;
    private bool _moving;
    private bool _refreshing;
    private bool _refreshAgain;
    private bool _listingRoots;
    private bool _listAgain;
    private readonly HashSet<TreeViewNode> _opening = [];

    internal LibraryPage(Backend backend)
    {
        _backend = backend;
        _files = new PhotoFiles(backend);
        InitializeComponent();

        Selection.Changed += ShowChosen;
        Split.Dragged += (_, by) =>
            TreeColumn.Width = new GridLength(Math.Clamp(TreeColumn.ActualWidth + by, 140, Math.Max(140, Root.ActualWidth - 260)));
        Viewer.Closed += index =>
        {
            Behind(Visibility.Visible);
            _ = FocusAsync(index);
        };

        // Raised on another thread, and for as long as the app runs: this screen listens only while it is shown.
        _onContent = () => DispatcherQueue.TryEnqueue(OnContent);
        Loaded += (_, _) =>
        {
            backend.Library.ContentChanged += _onContent;
            backend.Library.Start();
        };
        Unloaded += (_, _) =>
        {
            backend.Library.ContentChanged -= _onContent;
            _showing.End();
            Viewer.Close();
        };

        Folders.RootNodes.Add(Node(LibraryText.AllPhotos, PhotoFilter.None, mayHoldMore: false));
        _ = ShowAsync(PhotoFilter.None, LibraryText.AllPhotos);
        _ = ListRootsAsync();
    }

    Backend IPhotoGrid.Backend => _backend;

    public PhotoSelection Selection { get; } = new();

    /// <summary>The cells on screen, for measuring.</summary>
    internal IReadOnlyCollection<PhotoCell> Cells => _cells;

    internal ItemsView Grid => Photos;

    void IPhotoGrid.Entered(PhotoCell cell) => _cells.Add(cell);

    void IPhotoGrid.Left(PhotoCell cell) => _cells.Remove(cell);

    void IPhotoGrid.Ticked(int index)
    {
        Selection.Toggle(index);
        _from = index;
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
        }
        catch (OperationCanceledException)
        {
            // The window is closing.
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
    private async Task RenewAsync(TreeViewNode node)
    {
        if (node.HasUnrealizedChildren || _opening.Contains(node) || !_folders.TryGetValue(node, out var folder))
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

        if (!_folders.ContainsKey(node))
        {
            return;     // taken away while the answer was on its way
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
    private async void OnExpanding(TreeView sender, TreeViewExpandingEventArgs args)
    {
        var node = args.Node;
        if (!node.HasUnrealizedChildren || !_folders.TryGetValue(node, out var folder))
        {
            return;
        }

        node.HasUnrealizedChildren = false;
        _opening.Add(node);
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
        finally
        {
            _opening.Remove(node);
        }
    }

    private void OnFolderChosen(TreeView sender, TreeViewSelectionChangedEventArgs args)
    {
        if (sender.SelectedNode is { } node && _folders.TryGetValue(node, out var folder))
        {
            _ = ShowAsync(folder, node.Content as string ?? "");
        }
    }

    // ---- the photos ----

    private async Task ShowAsync(PhotoFilter filter, string name)
    {
        var turn = _showing.Begin(_backend.Closing);
        _asked = (filter, name);
        try
        {
            var pages = await PhotoPages.OpenAsync(_backend.Client, filter, TimeProvider.System, _backend.Closing, _backend.Note, cancellationToken: turn.Token);
            if (!turn.IsLatest)
            {
                return;     // another folder was chosen meanwhile
            }

            var list = _list = new PhotoList(pages, name);
            pages.CountChanged += () => OnCount(list);
            Selection.Clear();
            (_current, _from) = (null, null);
            Photos.ItemsSource = list;
            Photos.ScrollView?.ScrollTo(0, 0, new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
            Said.Text = "";
            ShowCount();
        }
        catch (OperationCanceledException)
        {
            // Another folder was chosen, or the window is closing.
        }
        catch (Exception ex) when (Retries.IsPassing(ex))
        {
            _backend.Note("The photos could not be listed", ex);
            if (turn.IsLatest)
            {
                _list = null;
                Photos.ItemsSource = null;
                Place.Text = name;
                Count.Text = "";
                Tell("The engine is not answering", ex.Message, again: true);
            }
        }
    }

    private void ShowCount()
    {
        if (_list is not { } list)
        {
            return;
        }

        Place.Text = list.Name;
        Count.Text = LibraryText.Photos(list.Count);
        if (list.Count > 0)
        {
            Tell(null, null);
        }
        else if (list.Pages.Filter == PhotoFilter.None)
        {
            Tell("No photos yet", "Tell NeonSift which folder holds your photos. It only reads them: nothing in the folder is changed, moved or uploaded. Folders are added in the installed NeonSift until this app has its settings.");
        }
        else
        {
            Tell("No photos here", "This folder holds no photos that NeonSift has scanned.");
        }
    }

    private void Tell(string? heading, string? text, bool again = false)
    {
        Message.Visibility = heading is null ? Visibility.Collapsed : Visibility.Visible;
        Photos.Visibility = heading is null ? Visibility.Visible : Visibility.Collapsed;
        MessageHeading.Text = heading ?? "";
        MessageText.Text = text ?? "";
        Again.Visibility = again ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnAgain(object sender, RoutedEventArgs e) => _ = ShowAsync(_asked.Filter, _asked.Name);

    // More photos, or fewer: every place may hold another photo now, so what was selected by place no longer is.
    private void OnCount(PhotoList list)
    {
        if (list != _list)
        {
            return;
        }

        if (Selection.Count > 0)
        {
            Selection.Clear();
            Said.Text = "The library changed, so nothing is selected any more.";
        }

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
                _ = ShowAsync(_asked.Filter, _asked.Name);      // the engine is back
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
        Chosen.Text = count == 0 ? "" : LibraryText.Selected(count);
        CopyChosen.Visibility = RevealChosen.Visibility = NoneChosen.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (count > 0)
        {
            Said.Text = "";
        }
    }

    private static (bool Ctrl, bool Shift) Held()
    {
        static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
        return (Down(VirtualKey.Control), Down(VirtualKey.Shift));
    }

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

        var (ctrl, shift) = Held();
        if (shift)
        {
            Selection.ExtendTo(slot.Index, _from ?? slot.Index, keep: ctrl);
        }
        else if (ctrl)
        {
            Selection.Toggle(slot.Index);
            _from = slot.Index;
        }
        else
        {
            Open(slot.Index);
        }
    }

    private void OnGridKey(object sender, KeyRoutedEventArgs e)
    {
        if (_list is not { } list)
        {
            return;
        }

        var (ctrl, _) = Held();
        switch (e.Key)
        {
            case VirtualKey.Space when _current is { } at:
                Selection.Toggle(at);
                _from = at;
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
                _moving = true;     // the grid moves the keyboard to another photo; OnGridFocus hears where
                return;
            default:
                return;
        }

        e.Handled = true;
    }

    private void OnGridKeyUp(object sender, KeyRoutedEventArgs e) => _moving = false;

    private void OnGridFocus(object sender, RoutedEventArgs e)
    {
        if (SlotAt(e.OriginalSource) is not { } slot || slot.Pages != _list?.Pages)
        {
            return;
        }

        _current = slot.Index;
        var (ctrl, shift) = Held();
        if (!shift)
        {
            _from = slot.Index;
        }
        else if (_moving)
        {
            Selection.ExtendTo(slot.Index, _from ?? slot.Index, keep: ctrl);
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
    private List<int> Targets(int? at)
    {
        if (at is { } index && !Selection.IsSelected(index))
        {
            return [index];
        }

        return Selection.Count > 0 ? [.. Selection.Indexes().Take(PhotoFiles.Most)] : [];
    }

    private void OnMenuOpening(object? sender, object e)
    {
        _menuAt ??= _current;       // opened from the keyboard
        var any = Targets(_menuAt).Count > 0;
        MenuOpen.IsEnabled = MenuReveal.IsEnabled = MenuCopy.IsEnabled = any;
        MenuSelect.Visibility = _menuAt is null ? Visibility.Collapsed : Visibility.Visible;
        MenuSelect.Text = _menuAt is { } at && Selection.IsSelected(at) ? "Unselect" : "Select";
        MenuNone.IsEnabled = Selection.Count > 0;
    }

    private void OnMenuClosed(object? sender, object e) =>
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _menuAt = null);      // after the command that was chosen

    private void OnMenuOpen(object sender, RoutedEventArgs e)
    {
        if (Targets(_menuAt) is [var first, ..])
        {
            Open(first);
        }
    }

    private void OnMenuSelect(object sender, RoutedEventArgs e)
    {
        if (_menuAt is { } at)
        {
            Selection.Toggle(at);
            _from = at;
        }
    }

    private void OnMenuReveal(object sender, RoutedEventArgs e) => _ = RevealAsync(Targets(_menuAt));

    private void OnMenuCopy(object sender, RoutedEventArgs e) => _ = CopyAsync(Targets(_menuAt), _menuAt is { } at && !Selection.IsSelected(at) ? 1 : Selection.Count);

    private void OnRevealChosen(object sender, RoutedEventArgs e) => _ = RevealAsync(Targets(null));

    private void OnCopyChosen(object sender, RoutedEventArgs e) => _ = CopyAsync(Targets(null), Selection.Count);

    /// <summary>The photos at some places. A place whose page has not been fetched is asked for; one that does not come is left out.</summary>
    private async Task<List<AssetInfo>> AssetsAsync(IEnumerable<int> indexes)
    {
        var assets = new List<AssetInfo>();
        if (_list is { } list)
        {
            foreach (var index in indexes.Where(index => index < list.Count))
            {
                var slot = list.Pages.At(index);
                if (slot.Asset is null)
                {
                    await list.Pages.NeedAsync(index);
                }

                if (slot.Asset is { } asset)
                {
                    assets.Add(asset);
                }
            }
        }

        return assets;
    }

    private async Task RevealAsync(List<int> targets)
    {
        try
        {
            // Explorer shows one file; of several it is the first.
            if (await AssetsAsync(targets.Take(1)) is [var asset])
            {
                Said.Text = await _files.RevealAsync(asset, _backend.Closing) ?? "";
            }
        }
        catch (OperationCanceledException)
        {
            // The window is closing.
        }
    }

    private async Task CopyAsync(List<int> targets, int asked)
    {
        try
        {
            Said.Text = "Copying…";
            Said.Text = await _files.CopyAsync(await AssetsAsync(targets), asked, _backend.Closing);
        }
        catch (OperationCanceledException)
        {
            // The window is closing.
        }
        catch (Exception ex)
        {
            _backend.Report("Photos could not be copied", ex);
            Said.Text = ex.Message;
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
            var files = await _files.FilesAsync(await AssetsAsync(Targets(dragged.Index)), _backend.Closing);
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

    // What the viewer covers is taken away while it is open, so neither Tab nor a screen reader
    // wanders into photos nobody can see. The grid keeps its place: it is shown again as it was.
    private void Behind(Visibility visibility) =>
        (Folders.Visibility, Split.Visibility, Shown.Visibility) = (visibility, visibility, visibility);

    /// <summary>Puts the keyboard on a photo, bringing it into view first: back from the viewer to where the person is now.</summary>
    private async Task FocusAsync(int index)
    {
        if (_list is not { } list || index >= list.Count)
        {
            return;
        }

        Photos.StartBringItemIntoView(index, new BringIntoViewOptions { AnimationDesired = false });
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
