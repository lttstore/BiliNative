using CommunityToolkit.Mvvm.ComponentModel;

namespace BiliNative.App.Models;

/// <summary>Display data shared by a download task and a downloaded group (one card in the download grids).</summary>
public abstract class DownloadEntry : ObservableObject
{
    private long _totalSize;

    /// <summary>BV id of the video the entry belongs to.</summary>
    public string Bvid { get; init; } = "";

    public string Title { get; init; } = "";

    /// <summary>Remote or ms-appx cover URI; null shows the placeholder.</summary>
    public string? CoverUri { get; init; }

    public long UpId { get; init; }

    public string? UpName { get; init; }

    /// <summary>Season type label of bangumi / film content (e.g. 番剧); null for ordinary videos.</summary>
    public string? BadgeText { get; init; }

    /// <summary>Size in bytes; 0 until the download has resolved its streams.</summary>
    public long TotalSize
    {
        get => _totalSize;
        set
        {
            if (SetProperty(ref _totalSize, value))
            {
                OnTotalSizeChanged();
            }
        }
    }

    public int DurationSeconds { get; init; }

    public MediaKind Kind { get; init; }

    protected virtual void OnTotalSizeChanged()
    {
    }
}
