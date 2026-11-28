using System.Collections.ObjectModel;
using System.ComponentModel;
using BiliNative.App.Models;

namespace BiliNative.App.Services;

/// <summary>Download manager as seen by the UI: observable lists plus task commands.</summary>
public interface IDownloadStore : INotifyPropertyChanged
{
    /// <summary>Completed downloads (已缓存视频), one entry per video or collection.</summary>
    ObservableCollection<DownloadGroup> Groups { get; }

    /// <summary>Unfinished tasks (正在缓存).</summary>
    ObservableCollection<DownloadTask> Tasks { get; }

    /// <summary>Number of tasks downloaded at the same time.</summary>
    int ParallelCount { get; }

    void SetParallelCount(int count);

    DownloadGroup? FindGroup(long groupId);

    void Pause(DownloadTask task);

    /// <summary>Starts or restarts a paused or failed task.</summary>
    void Start(DownloadTask task);

    void StartAll();

    void PauseAll();

    void DeleteTask(DownloadTask task);

    void DeleteAllTasks();

    void DeleteGroup(DownloadGroup group);

    void DeleteGroupItem(DownloadGroup group, DownloadTask item);

    void DeleteAllGroups();

    /// <summary>Applies a new order to <see cref="Groups"/>; <paramref name="order"/> holds the same groups.</summary>
    void SortGroups(IReadOnlyList<DownloadGroup> order);

    void SortTasks(IReadOnlyList<DownloadTask> order);
}
