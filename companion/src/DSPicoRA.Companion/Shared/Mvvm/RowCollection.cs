using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace DSPicoRA.Companion.Shared.Mvvm;

/// <summary>
/// An ObservableCollection that can take a whole new content in one change: the lists hear one Reset instead of one
/// Add per row, so a 100-row set lays out once rather than a hundred times.
/// </summary>
public sealed class RowCollection<T> : ObservableCollection<T>
{
    public void ReplaceAll(IEnumerable<T> items)
    {
        CheckReentrancy();
        Items.Clear();
        foreach (var item in items)
            Items.Add(item);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
