using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using NeonSift.Contracts;
using NeonSift.EngineHost;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;

namespace NeonSift.WinUiTrial;

public sealed partial class MainWindow : Window
{
    // What each line of the tree shows the photos of. The node objects are kept alive by being here.
    private readonly Dictionary<TreeViewNode, PhotoFilter> _filters = [];
    private readonly EngineSupervisor? _engine;
    private IReadOnlyList<VolumeInfo> _volumes = [];
    private CancellationTokenSource _viewing = new();
    private PhotoList? _list;
    private PhotoItem? _open;
    private int _asked;
    private bool _closing;
    private bool _counting;

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(Bar);
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1600, 1000));

        // The tree and the grid handle arrows themselves, so the viewer listens before them.
        Root.PreviewKeyDown += OnKey;

        if (Trial.Data is not { } data)
        {
            Status.Text = "No data folder";
            Message.Text = "Start the trial with --data and a folder that holds a copy of a NeonSift catalog. It never opens the installed NeonSift's catalog by itself, because it would upgrade it.";
            return;
        }

        _engine = Trial.StartEngine(data);
        _engine.Changed += state => DispatcherQueue.TryEnqueue(() => OnEngine(state));
        AppWindow.Closing += OnClosing;
        _ = StartAsync();
    }

    internal PhotoList? List => _list;

    internal ItemsView Grid => Photos;

    private async Task StartAsync()
    {
        try
        {
            // Together: the photos do not wait for the tree.
            var photos = ShowAsync(PhotoFilter.None);
            var volumes = Trial.Client.GetVolumesAsync();
            var roots = Trial.Client.GetRootsAsync();
            await photos;
            _volumes = await volumes;

            Folders.RootNodes.Add(Node("All photos", PhotoFilter.None, mayHoldMore: false));
            foreach (var root in await roots)
            {
                var name = root.RelativePath.Length == 0 ? root.VolumeLabel : $"{Path.GetFileName(root.RelativePath)} ({root.VolumeLabel})";
                Folders.RootNodes.Add(Node(name, new PhotoFilter((Guid[])[root.VolumeId], root.RelativePath), mayHoldMore: true));
            }

            if (Trial.MeasureTo is { } to)
            {
                await new Measure(this).RunAsync(to);
            }
        }
        catch (Exception ex)
        {
            Trial.Note($"start: {ex}");
            Message.Text = ex.Message;
        }
    }

    private void OnEngine(EngineState state) => Message.Text = state switch
    {
        EngineState.Failed failed => failed.Reason,
        EngineState.Waiting waiting => waiting.Reason,
        _ => "",
    };

    // The engine is told to stop and finishes its writes before the window goes, as in the MAUI app.
    private async void OnClosing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        if (_closing || _engine is null)
        {
            return;
        }

        args.Cancel = true;
        _closing = true;
        AppWindow.Hide();
        Trial.StopLoading();
        try
        {
            await _engine.DisposeAsync();
        }
        catch (Exception ex)
        {
            Trial.Note($"closing: {ex}");       // the window still goes, or the app would stay behind unseen
        }
        finally
        {
            Close();
        }
    }

    // ---- the tree ----

    private TreeViewNode Node(string name, PhotoFilter filter, bool mayHoldMore)
    {
        var node = new TreeViewNode { Content = name, HasUnrealizedChildren = mayHoldMore };
        _filters[node] = filter;
        return node;
    }

    private async void OnExpanding(TreeView sender, TreeViewExpandingEventArgs args)
    {
        if (!args.Node.HasUnrealizedChildren || !_filters.TryGetValue(args.Node, out var filter))
        {
            return;
        }

        args.Node.HasUnrealizedChildren = false;
        try
        {
            foreach (var name in await Trial.Client.GetSubfoldersAsync(filter.Volumes[0], filter.Folder))
            {
                var folder = string.IsNullOrEmpty(filter.Folder) ? name : $@"{filter.Folder}\{name}";
                args.Node.Children.Add(Node(name, filter with { Folder = folder }, mayHoldMore: true));
            }
        }
        catch (HttpRequestException ex)
        {
            Trial.Note($"folders: {ex.Message}");
            args.Node.HasUnrealizedChildren = true;
        }
    }

    private async void OnFolderChosen(TreeView sender, TreeViewSelectionChangedEventArgs args)
    {
        if (sender.SelectedNode is { } node && _filters.TryGetValue(node, out var filter))
        {
            await ShowAsync(filter);
        }
    }

    private void OnDivider(object? sender, double by) =>
        TreeColumn.Width = new GridLength(Math.Clamp(TreeColumn.ActualWidth + by, 140, Math.Max(140, Root.ActualWidth - 260)));

    // ---- the grid ----

    internal async Task ShowAsync(PhotoFilter filter)
    {
        var asked = ++_asked;
        try
        {
            var list = await PhotoList.OpenAsync(filter, DispatcherQueue);
            if (asked != _asked)
            {
                return;     // another folder was chosen meanwhile
            }

            _list = list;
            Photos.ItemsSource = list;
            Photos.ScrollView?.ScrollTo(0, 0, new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
            Message.Text = list.Count == 0 ? "No photos here." : "";
            Status.Text = string.Create(CultureInfo.CurrentCulture, $"{list.Count:N0} photos");
        }
        catch (HttpRequestException ex)
        {
            Message.Text = ex.Message;
        }
    }

    // Counted once the changes are over: the control gives no count without making a list of all that is selected.
    private void OnSelectionChanged(ItemsView sender, ItemsViewSelectionChangedEventArgs args)
    {
        if (!_counting)
        {
            _counting = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, CountSelected);
        }
    }

    private void CountSelected()
    {
        _counting = false;
        var count = Photos.SelectedItems.Count;
        Chosen.Text = count == 0 ? "" : string.Create(CultureInfo.CurrentCulture, $"{count:N0} selected");
    }

    private void OnSelectNone(object sender, RoutedEventArgs e) => Photos.DeselectAll();

    // A right click acts on what is selected, or on the photo under it when that is not.
    private void OnRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        for (var at = e.OriginalSource as DependencyObject; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (at is PhotoCell { Item: { } item })
            {
                if (!Photos.IsSelected(item.Index))
                {
                    Photos.DeselectAll();
                    Photos.Select(item.Index);
                }

                return;
            }
        }
    }

    // ---- dragging out ----

    private async void OnDragStarting(UIElement sender, DragStartingEventArgs args)
    {
        if ((sender as ItemContainer)?.Child is not PhotoCell { Item: { } dragged })
        {
            args.Cancel = true;
            return;
        }

        // The whole selection when the dragged photo is part of it, as in Explorer.
        List<PhotoItem> items = Photos.IsSelected(dragged.Index) ? [.. Photos.SelectedItems.OfType<PhotoItem>().Take(MostDragged)] : [dragged];
        args.Data.RequestedOperation = DataPackageOperation.Copy;        // never a move: the photos stay where they are
        args.AllowedOperations = DataPackageOperation.Copy;

        var deferral = args.GetDeferral();
        try
        {
            var files = await FilesAsync(items);
            if (files.Count == 0)
            {
                args.Cancel = true;
                return;
            }

            args.Data.SetStorageItems(files, readOnly: true);
        }
        catch (Exception ex)
        {
            Trial.Note($"drag: {ex}");
            args.Cancel = true;
        }
        finally
        {
            deferral.Complete();
        }
    }

    internal async Task<List<IStorageItem>> FilesAsync(IEnumerable<PhotoItem> items)
    {
        var files = new List<IStorageItem>();
        foreach (var item in items)
        {
            if (await PathAsync(item) is { } path && File.Exists(path))
            {
                files.Add(await StorageFile.GetFileFromPathAsync(path));
            }
        }

        return files;
    }

    // Each photo's path is a request of its own today; a real version would ask for all of them at once.
    private const int MostDragged = 200;

    internal async Task<string?> PathAsync(PhotoItem item)
    {
        await item.List.NeedAsync(item.Index);
        if (item.Asset is not { } asset || await Trial.Client.GetAssetAsync(asset.AssetId) is not { } detail)
        {
            return null;
        }

        return _volumes.FirstOrDefault(v => v.VolumeId == asset.VolumeId)?.MountPath is { } mount
            ? Path.Combine(mount, detail.Folder, asset.FileName)
            : null;
    }

    private async void OnReveal(object sender, RoutedEventArgs e)
    {
        if ((_open ?? Photos.SelectedItems.OfType<PhotoItem>().FirstOrDefault()) is { } item
            && await PathAsync(item) is { } path && RevealPaths.Normalize(path) is { } full && File.Exists(full))
        {
            using var explorer = Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{full}\"") { UseShellExecute = false });
        }
    }

    // ---- one photo ----

    private async void OnOpen(ItemsView sender, ItemsViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is PhotoItem item)
        {
            await OpenAsync(item);
        }
    }

    private async void OnOpenSelected(object sender, RoutedEventArgs e)
    {
        if (Photos.SelectedItems.OfType<PhotoItem>().FirstOrDefault() is { } item)
        {
            await OpenAsync(item);
        }
    }

    internal async Task OpenAsync(PhotoItem item)
    {
        _open = item;
        _viewing.Cancel();
        var viewing = _viewing = new CancellationTokenSource();
        Viewer.Visibility = Visibility.Visible;
        Previous.IsEnabled = item.Index > 0;
        Next.IsEnabled = item.Index < item.List.Count - 1;
        Zoom.Focus(FocusState.Programmatic);
        try
        {
            await item.List.NeedAsync(item.Index);
            if (viewing.IsCancellationRequested || item.Asset is not { } asset)
            {
                return;
            }

            FileName.Text = asset.FileName;
            Facts.Text = "";
            Large.Source = asset.ThumbnailKey is { } small ? Pictures.Ready(small) : null;       // at once, until the large one is here
            Zoom.ChangeView(0, 0, 1, disableAnimation: true);

            var detail = Trial.Client.GetAssetAsync(asset.AssetId, viewing.Token);
            if (asset.PreviewKey is { } key)
            {
                var picture = await Pictures.LoadAsync(key, keep: false, viewing.Token);
                if (!viewing.IsCancellationRequested)
                {
                    Large.Source = picture;
                }
            }

            if (await detail is { } about && !viewing.IsCancellationRequested)
            {
                Facts.Text = string.Join('\n', new[]
                {
                    asset.CapturedAt?.ToString("f", CultureInfo.CurrentCulture) ?? "No date recorded",
                    asset.CameraModel,
                    asset.LensModel,
                    $"{asset.Width} x {asset.Height}, {about.FileSizeBytes / 1024.0:N0} KB",
                    $@"{about.VolumeLabel}\{about.Folder}",
                }.Where(line => !string.IsNullOrWhiteSpace(line)));
            }
        }
        catch (OperationCanceledException)
        {
            // Another photo was opened.
        }
        catch (HttpRequestException ex)
        {
            Facts.Text = ex.Message;
        }
    }

    private async void Step(int by)
    {
        if (_open is { } open && open.Index + by >= 0 && open.Index + by < open.List.Count)
        {
            await OpenAsync(open.List.At(open.Index + by));
        }
    }

    internal void CloseViewer()
    {
        _viewing.Cancel();
        Viewer.Visibility = Visibility.Collapsed;
        Large.Source = null;
        if (_open is { } open && open.List == _list)
        {
            // Back to where the person is now, not where they came from.
            Photos.DeselectAll();
            Photos.Select(open.Index);
            Photos.StartBringItemIntoView(open.Index, new BringIntoViewOptions { AnimationDesired = false });
            Photos.Focus(FocusState.Programmatic);
        }

        _open = null;
    }

    private void OnPrevious(object sender, RoutedEventArgs e) => Step(-1);

    private void OnNext(object sender, RoutedEventArgs e) => Step(1);

    private void OnCloseViewer(object sender, RoutedEventArgs e) => CloseViewer();

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (_open is null)
        {
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.Escape:
                CloseViewer();
                break;
            case VirtualKey.Left:
                Step(-1);
                break;
            case VirtualKey.Right:
                Step(1);
                break;
            default:
                return;
        }

        e.Handled = true;
    }
}
