using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace YoutubeDownloadHelper.App.ViewModels;

/// <summary>An observable list that can be refilled with one <see cref="NotifyCollectionChangedAction.Reset"/>.</summary>
public sealed class RowCollection<T> : ObservableCollection<T>
{
    public void ReplaceAll(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        CheckReentrancy();
        Items.Clear();
        foreach (var item in items)
        {
            Items.Add(item);
        }

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
