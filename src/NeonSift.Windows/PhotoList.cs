using System.Collections;
using System.Collections.Specialized;
using NeonSift.Presentation;

namespace NeonSift.WindowsApp;

/// <summary>
/// <see cref="PhotoPages"/> as the list a grid control takes: it is asked for a count and for
/// the places it is about to show, never for all of them.
/// </summary>
internal sealed partial class PhotoList : IList, INotifyCollectionChanged
{
    public PhotoList(PhotoPages pages, string name)
    {
        (Pages, Name) = (pages, name);

        // More photos, or fewer: every place may hold another photo now.
        pages.CountChanged += () => CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    public PhotoPages Pages { get; }

    /// <summary>What it is the photos of, as the tree names it.</summary>
    public string Name { get; }

    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    public int Count => Pages.Count;

    public object? this[int index]
    {
        get => Pages.At(index);
        set => throw new NotSupportedException();
    }

    public int IndexOf(object? value) => value is PhotoSlot slot && slot.Pages == Pages && slot.Index < Count ? slot.Index : -1;

    public bool Contains(object? value) => IndexOf(value) >= 0;

    public IEnumerator GetEnumerator()
    {
        for (var i = 0; i < Count; i++)
        {
            yield return Pages.At(i);
        }
    }

    public bool IsReadOnly => true;

    public bool IsFixedSize => false;

    public bool IsSynchronized => false;

    public object SyncRoot => this;

    public void CopyTo(Array array, int index) => throw new NotSupportedException();

    public int Add(object? value) => throw new NotSupportedException();

    public void Clear() => throw new NotSupportedException();

    public void Insert(int index, object? value) => throw new NotSupportedException();

    public void Remove(object? value) => throw new NotSupportedException();

    public void RemoveAt(int index) => throw new NotSupportedException();
}
