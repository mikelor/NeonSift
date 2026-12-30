using System.Collections;
using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Dispatching;
using NeonSift.Contracts;

namespace NeonSift.WinUiTrial;

/// <summary>One place in the grid. The photo in it arrives with its page.</summary>
public sealed partial class PhotoItem(PhotoList list, int index) : INotifyPropertyChanged
{
    public PhotoList List { get; } = list;

    public int Index { get; } = index;

    public AssetInfo? Asset { get; private set; }

    /// <summary>Set on the first photo of each month.</summary>
    public string? Month { get; private set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Whether a cell is waiting for this photo.</summary>
    internal bool IsAwaited => PropertyChanged is not null;

    internal void Fill(AssetInfo asset, string? month)
    {
        (Asset, Month) = (asset, month);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Asset)));
    }
}

/// <summary>
/// The whole filtered catalog as a list the grid can index, of which only the pages that were looked at
/// are fetched. The grid asks for a count and for the items it is about to show, never for all of them.
/// </summary>
public sealed partial class PhotoList(PhotoFilter filter, int total, DispatcherQueue ui) : IList
{
    private const int PageSize = 100;
    private readonly PhotoItem?[] _items = new PhotoItem?[total];
    private readonly Dictionary<int, Task> _pages = [];

    public PhotoFilter Filter { get; } = filter;

    public int Count => _items.Length;

    public object? this[int index]
    {
        get => At(index);
        set => throw new NotSupportedException();
    }

    public PhotoItem At(int index) => _items[index] ??= new PhotoItem(this, index);

    public static async Task<PhotoList> OpenAsync(PhotoFilter filter, DispatcherQueue ui)
    {
        var first = await Trial.Client.GetAssetsAsync(0, PageSize, filter);
        var list = new PhotoList(filter, (int)first.Total, ui);
        list._pages[0] = Task.CompletedTask;
        list.Fill(first, null);
        return list;
    }

    /// <summary>Fetches the page a photo is on, once. Call on the window's thread.</summary>
    public Task NeedAsync(int index)
    {
        var page = index / PageSize;
        if (!_pages.TryGetValue(page, out var loading))
        {
            _pages[page] = loading = LoadAsync(page);
        }

        return loading;
    }

    private async Task LoadAsync(int page)
    {
        for (var failures = 1; ; failures++)
        {
            try
            {
                // One photo more than the page, to know whether its first one begins a month.
                var lead = page > 0 ? 1 : 0;
                var got = await Trial.Client.GetAssetsAsync((page * PageSize) - lead, PageSize + lead, Filter, Trial.Closing);
                Fill(got, lead == 1 && got.Items.Count > 0 ? MonthOf(got.Items[0]) : null, lead);
                return;
            }
            catch (Exception ex) when (Trial.IsPassing(ex))
            {
                Trial.Note($"page {page}, failure {failures}: {ex.Message}");
            }
            catch (OperationCanceledException) when (Trial.Closing.IsCancellationRequested)
            {
                return;
            }

            await Task.Delay(Trial.PauseAfter(failures), Trial.Closing).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            if (Trial.Closing.IsCancellationRequested)
            {
                return;
            }

            if (!IsAwaited(page))
            {
                _pages.Remove(page);        // nobody is looking; asked for again when somebody is
                return;
            }
        }
    }

    private bool IsAwaited(int page)
    {
        for (var i = page * PageSize; i < Math.Min(Count, (page + 1) * PageSize); i++)
        {
            if (_items[i] is { IsAwaited: true })
            {
                return true;
            }
        }

        return false;
    }

    private void Fill(AssetPage got, string? previous, int lead = 0)
    {
        System.Diagnostics.Debug.Assert(ui.HasThreadAccess);
        for (var i = lead; i < got.Items.Count && got.Skip + i < Count; i++)
        {
            var month = MonthOf(got.Items[i]);
            At(got.Skip + i).Fill(got.Items[i], month == previous ? null : month);
            previous = month;
        }
    }

    private static string MonthOf(AssetInfo asset) => asset.CapturedAt?.ToString("MMMM yyyy", CultureInfo.CurrentCulture) ?? "No date";

    public int IndexOf(object? value) => value is PhotoItem item && item.List == this ? item.Index : -1;

    public bool Contains(object? value) => IndexOf(value) >= 0;

    public IEnumerator GetEnumerator()
    {
        for (var i = 0; i < Count; i++)
        {
            yield return At(i);
        }
    }

    public bool IsReadOnly => true;

    public bool IsFixedSize => true;

    public bool IsSynchronized => false;

    public object SyncRoot => this;

    public void CopyTo(Array array, int index) => throw new NotSupportedException();

    public int Add(object? value) => throw new NotSupportedException();

    public void Clear() => throw new NotSupportedException();

    public void Insert(int index, object? value) => throw new NotSupportedException();

    public void Remove(object? value) => throw new NotSupportedException();

    public void RemoveAt(int index) => throw new NotSupportedException();
}
