using System.Collections.ObjectModel;
using System.Collections.Specialized;

namespace TamrielManager.App.ViewModels;

/// <summary>A list whose whole content is replaced with a single notification, so grids lay out once.</summary>
public sealed class RowList<T> : ObservableCollection<T>
{
    /// <summary>True while grids react to a replacement; a cleared selection then is not the user's doing.</summary>
    public bool IsReplacing { get; private set; }
    public void Replace(IEnumerable<T> rows)
    {
        IsReplacing = true;
        try
        {
            Items.Clear(); foreach (var r in rows) Items.Add(r);
            OnPropertyChanged(new(nameof(Count))); OnPropertyChanged(new("Item[]")); OnCollectionChanged(new(NotifyCollectionChangedAction.Reset));
        }
        finally { IsReplacing = false; }
    }
}
