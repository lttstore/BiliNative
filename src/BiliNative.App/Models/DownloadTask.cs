namespace BiliNative.App.Models;

/// <summary>One downloadable item. Completed tasks live inside a <see cref="DownloadGroup"/>.</summary>
public sealed class DownloadTask : DownloadEntry
{
    private DownloadStatus _status;
    private long _loadedSize;
    private string? _errorMessage;
    private string? _filePath;

    public long ItemId { get; init; }

    /// <summary>Part (cid) of the video.</summary>
    public long Cid { get; init; }

    /// <summary>Season or part this item belongs to inside a collection; null when the collection is not split.</summary>
    public string? TabName { get; init; }

    /// <summary>Quality (qn) the item was saved in; 0 for audio and before the streams are resolved.</summary>
    public int Quality { get; set; }

    /// <summary>Exported file of a completed item; null before completion.</summary>
    public string? FilePath
    {
        get => _filePath;
        set => SetProperty(ref _filePath, value);
    }

    public DownloadStatus Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(ControlButtonText));
                OnPropertyChanged(nameof(IsRunning));
            }
        }
    }

    public long LoadedSize
    {
        get => _loadedSize;
        set
        {
            if (SetProperty(ref _loadedSize, value))
            {
                OnPropertyChanged(nameof(Progress));
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    /// <summary>Download progress in percent (0-100).</summary>
    public double Progress => TotalSize > 0 ? Math.Min(100, LoadedSize * 100.0 / TotalSize) : 0;

    public bool IsRunning => Status is DownloadStatus.Connecting or DownloadStatus.Downloading;

    public string StatusText
    {
        get
        {
            var text = Status switch
            {
                DownloadStatus.Connecting => "链接中",
                DownloadStatus.Downloading => TotalSize > 0
                    ? $"缓存中：{DownloadFormat.Size(LoadedSize)}/{DownloadFormat.Size(TotalSize)}"
                    : "缓存中",
                DownloadStatus.Pending => "等待下载",
                DownloadStatus.Paused => "已暂停",
                DownloadStatus.Completed => "已完成",
                DownloadStatus.Error or DownloadStatus.NotAllowed => "下载错误",
                DownloadStatus.Damaged => "文件损坏",
                _ => "",
            };
            return Status == DownloadStatus.Error && !string.IsNullOrEmpty(ErrorMessage) ? $"{text}（{ErrorMessage}）" : text;
        }
    }

    protected override void OnTotalSizeChanged()
    {
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(StatusText));
    }

    /// <summary>Label of the hover-layer control button; empty when the state has no control.</summary>
    public string ControlButtonText => Status switch
    {
        DownloadStatus.Connecting or DownloadStatus.Downloading or DownloadStatus.Pending => "暂停缓存",
        DownloadStatus.Paused => "开始缓存",
        DownloadStatus.Error or DownloadStatus.NotAllowed or DownloadStatus.Damaged => "重新下载",
        _ => "",
    };
}
