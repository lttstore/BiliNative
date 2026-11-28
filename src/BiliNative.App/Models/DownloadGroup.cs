using System.Collections.ObjectModel;

namespace BiliNative.App.Models;

/// <summary>
/// A downloaded video or collection: the completed parts of one video and kind. A group with more than one item is
/// shown as a collection; <see cref="DownloadEntry.TotalSize"/> is the sum of its items.
/// </summary>
public sealed class DownloadGroup : DownloadEntry
{
    public long GroupId { get; init; }

    /// <summary>Completed items in display order.</summary>
    public ObservableCollection<DownloadTask> Items { get; } = [];

    public bool IsCollection => Items.Count > 1;
}
