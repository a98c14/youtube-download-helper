using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using YoutubeDownloadHelper.Contracts.Queue;

namespace YoutubeDownloadHelper.Client.Store;

/// <summary>Completed and skipped items, newest first (by when they got there, then ID), as <c>GET /history</c> lists them.</summary>
internal sealed class HistoryCollection : ObservableCollection<ItemInfo>
{
    private readonly Dictionary<long, ItemInfo> _byId = [];

    public ItemInfo? Find(long id) => _byId.GetValueOrDefault(id);

    /// <summary>Replaces everything with one <see cref="NotifyCollectionChangedAction.Reset"/>.</summary>
    public void ReplaceAll(IEnumerable<ItemInfo> items)
    {
        CheckReentrancy();
        Items.Clear();
        _byId.Clear();
        foreach (var item in items.OrderBy(i => i, Comparer<ItemInfo>.Create(Compare)))
        {
            if (_byId.TryAdd(item.Id, item))
            {
                Items.Add(item);
            }
        }

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    /// <summary>Adds the item in its place, or replaces the one with its ID.</summary>
    public void Upsert(ItemInfo item)
    {
        if (_byId.ContainsKey(item.Id))
        {
            _byId[item.Id] = item;
            var index = IndexOfId(item.Id);
            this[index] = item;
            // Its place among the others (which are in order).
            var target = 0;
            for (var i = 0; i < Count; i++)
            {
                if (i != index && Compare(this[i], item) < 0)
                {
                    target++;
                }
            }

            if (target != index)
            {
                Move(index, target);
            }

            return;
        }

        _byId[item.Id] = item;
        var at = 0;
        while (at < Count && Compare(this[at], item) < 0)
        {
            at++;
        }

        Insert(at, item);
    }

    public bool RemoveId(long id)
    {
        if (!_byId.Remove(id))
        {
            return false;
        }

        RemoveAt(IndexOfId(id));
        return true;
    }

    /// <summary>Newest first.</summary>
    private static int Compare(ItemInfo a, ItemInfo b)
    {
        var byTime = b.UpdatedAt.CompareTo(a.UpdatedAt);
        return byTime != 0 ? byTime : b.Id.CompareTo(a.Id);
    }

    private int IndexOfId(long id)
    {
        for (var i = 0; i < Count; i++)
        {
            if (this[i].Id == id)
            {
                return i;
            }
        }

        throw new InvalidOperationException($"Item {id} is not in the history.");
    }
}
