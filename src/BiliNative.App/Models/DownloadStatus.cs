namespace BiliNative.App.Models;

/// <summary>Task states of the download manager.</summary>
public enum DownloadStatus
{
    Connecting,
    Downloading,
    Pending,
    Paused,
    Completed,
    Error,
    NotAllowed,
    Damaged,
}
