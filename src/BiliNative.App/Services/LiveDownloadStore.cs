using System.Collections.ObjectModel;
using BiliNative.App.Models;
using BiliNative.Download;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;

namespace BiliNative.App.Services;

/// <summary>
/// Download store backed by <see cref="DownloadManager"/>. Unfinished jobs are listed in <see cref="Tasks"/> in queue
/// order; completed and damaged jobs are grouped per video and kind in <see cref="Groups"/>. Manager events arrive on
/// pool threads: they are coalesced per job and applied on the UI dispatcher from the manager's latest snapshot, so
/// the lists only change on the UI thread and a late progress event can never overwrite a newer state.
/// </summary>
public sealed class LiveDownloadStore : ObservableObject, IDownloadStore
{
    private readonly DownloadManager _manager;
    private readonly DispatcherQueue _dispatcher;

    private readonly Lock _pendingGate = new();
    private readonly HashSet<long> _pending = [];
    private bool _flushQueued;

    /// <summary>Last applied snapshot per job id.</summary>
    private readonly Dictionary<long, DownloadJob> _jobs = [];

    /// <summary>Unfinished jobs by id.</summary>
    private readonly Dictionary<long, DownloadTask> _tasks = [];

    /// <summary>Finished jobs by id: the group and the item that show them.</summary>
    private readonly Dictionary<long, (DownloadGroup Group, DownloadTask Item)> _items = [];

    private readonly Dictionary<(string Bvid, MediaKind Kind), DownloadGroup> _groups = [];

    /// <summary>Jobs removed from the lists while their deletion is still running.</summary>
    private readonly HashSet<long> _deleting = [];

    private long _lastGroupId;
    private bool _ready;
    private int _parallelCount = AppSettings.Current.Download.ParallelCount;

    public LiveDownloadStore(DownloadManager manager, DispatcherQueue dispatcher)
    {
        _manager = manager;
        _dispatcher = dispatcher;
        _manager.JobChanged += (_, job) => Schedule(job.Id);
        _manager.JobRemoved += (_, id) => Schedule(id);
    }

    public ObservableCollection<DownloadGroup> Groups { get; } = [];

    public ObservableCollection<DownloadTask> Tasks { get; } = [];

    public int ParallelCount => _parallelCount;

    /// <summary>
    /// Loads the persisted jobs off the UI thread, then fills the lists. Must be called on the UI thread.
    /// Returns false when the job list could not be loaded; the store then stays empty.
    /// </summary>
    public async Task<bool> InitializeAsync()
    {
        try
        {
            await Task.Run(() => _manager.InitializeAsync());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Write("download", $"initialize failed: {ex}");
            return false;
        }

        _ready = true;
        Run(() => _manager.ParallelCount = _parallelCount);
        foreach (var job in _manager.Jobs)
        {
            Apply(job.Id, job);
        }
        return true;
    }

    public void SetParallelCount(int count)
    {
        count = Math.Clamp(count, 1, DownloadSettings.MaxParallelCount);
        if (count == _parallelCount)
        {
            return;
        }
        _parallelCount = count;
        Run(() => _manager.ParallelCount = count);
        AppSettings.Current.Download.ParallelCount = count;
        AppSettings.Current.Save();
        OnPropertyChanged(nameof(ParallelCount));
    }

    public DownloadGroup? FindGroup(long groupId) => Groups.FirstOrDefault(g => g.GroupId == groupId);

    public void Pause(DownloadTask task) => Run(() => _manager.Pause(task.ItemId));

    public void Start(DownloadTask task) => Run(() => _manager.Start(task.ItemId));

    public void StartAll() => Run(_manager.StartAll);

    public void PauseAll() => Run(_manager.PauseAll);

    public void DeleteTask(DownloadTask task) => Delete([task.ItemId]);

    public void DeleteAllTasks() => Delete(Tasks.Select(t => t.ItemId).ToList());

    public void DeleteGroup(DownloadGroup group) => Delete(group.Items.Select(i => i.ItemId).ToList());

    public void DeleteGroupItem(DownloadGroup group, DownloadTask item) => Delete([item.ItemId]);

    public void DeleteAllGroups() => Delete(Groups.SelectMany(g => g.Items).Select(i => i.ItemId).ToList());

    public void SortGroups(IReadOnlyList<DownloadGroup> order)
    {
        Reorder(order.SelectMany(g => g.Items).Select(i => i.ItemId).ToList());
        MoveTo(Groups, order);
    }

    public void SortTasks(IReadOnlyList<DownloadTask> order)
    {
        Reorder(order.Select(t => t.ItemId).ToList());
        MoveTo(Tasks, order);
    }

    #region Manager commands

    /// <summary>Runs a manager command once the job list is loaded; failures are logged instead of reaching the UI.</summary>
    private void Run(Action command)
    {
        if (!_ready)
        {
            return;
        }
        try
        {
            command();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Write("download", $"command failed: {ex.Message}");
        }
    }

    /// <summary>Removes the jobs from the lists at once and deletes them (exported files go to the Recycle Bin).</summary>
    private void Delete(IReadOnlyList<long> ids)
    {
        if (!_ready)
        {
            return;
        }
        foreach (var id in ids)
        {
            if (_deleting.Add(id))
            {
                Remove(id);
                _ = DeleteAsync(id);
            }
        }
    }

    private async Task DeleteAsync(long id)
    {
        try
        {
            await _manager.DeleteAsync(id, deleteOutput: true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Write("download", $"delete {id} failed: {ex.Message}");
        }

        // Back on the UI thread: a job whose deletion failed shows up again.
        _deleting.Remove(id);
        Refresh(id);
    }

    /// <summary>Applies a user ordering and takes over the orders the manager assigned.</summary>
    private void Reorder(IReadOnlyList<long> ids)
    {
        Run(() =>
        {
            _manager.Reorder(ids);
            foreach (var id in ids)
            {
                if (_manager.Find(id) is { } job && _jobs.ContainsKey(id))
                {
                    _jobs[id] = job;
                }
            }
        });
    }

    private static void MoveTo<T>(ObservableCollection<T> target, IReadOnlyList<T> order)
    {
        for (var i = 0; i < order.Count; i++)
        {
            var current = target.IndexOf(order[i]);
            if (current >= 0 && current != i)
            {
                target.Move(current, i);
            }
        }
    }

    #endregion

    #region Manager events

    /// <summary>Pool thread: remembers the job and queues one flush for all jobs changed in the meantime.</summary>
    private void Schedule(long id)
    {
        lock (_pendingGate)
        {
            _pending.Add(id);
            if (_flushQueued)
            {
                return;
            }
            _flushQueued = true;
        }
        if (!_dispatcher.TryEnqueue(Flush))
        {
            lock (_pendingGate)
            {
                _flushQueued = false;
            }
        }
    }

    private void Flush()
    {
        long[] ids;
        lock (_pendingGate)
        {
            ids = [.. _pending];
            _pending.Clear();
            _flushQueued = false;
        }

        // Before the initial load completes the manager must not be queried; the load reads the final state.
        if (!_ready)
        {
            return;
        }
        foreach (var id in ids)
        {
            Refresh(id);
        }
    }

    private void Refresh(long id)
    {
        DownloadJob? job;
        try
        {
            job = _manager.Find(id);
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        Apply(id, job);
    }

    #endregion

    #region Mirroring

    private void Apply(long id, DownloadJob? job)
    {
        if (_deleting.Contains(id))
        {
            return;
        }
        if (job is null)
        {
            Remove(id);
            return;
        }

        var orderChanged = !_jobs.TryGetValue(id, out var previous) || previous.Order != job.Order;
        _jobs[id] = job;
        if (job.IsFinished)
        {
            RemoveTask(id);
            ApplyFinished(job, orderChanged);
        }
        else
        {
            RemoveItem(id);
            ApplyUnfinished(job, orderChanged);
        }
    }

    private void Remove(long id)
    {
        RemoveTask(id);
        RemoveItem(id);
        _jobs.Remove(id);
    }

    private void ApplyUnfinished(DownloadJob job, bool orderChanged)
    {
        if (!_tasks.TryGetValue(job.Id, out var task))
        {
            var request = job.Request;
            task = CreateItem(job, request.PartCount > 1
                ? $"{request.Title} {PartLabel(request)}"
                : request.Title);
            _tasks[job.Id] = task;
            orderChanged = true;
        }
        Update(task, job);
        if (orderChanged)
        {
            Place(Tasks, task, t => _jobs[t.ItemId].Order, t => t.ItemId);
        }
    }

    private void RemoveTask(long id)
    {
        if (_tasks.Remove(id, out var task))
        {
            Tasks.Remove(task);
        }
    }

    private void ApplyFinished(DownloadJob job, bool orderChanged)
    {
        var request = job.Request;
        if (!_items.TryGetValue(job.Id, out var entry))
        {
            var kind = request.Kind.ToMediaKind();
            var key = (request.Bvid, kind);
            if (!_groups.TryGetValue(key, out var group))
            {
                group = new DownloadGroup
                {
                    GroupId = ++_lastGroupId,
                    Bvid = request.Bvid,
                    Title = request.Title,
                    CoverUri = request.CoverUrl,
                    UpId = request.OwnerMid,
                    UpName = request.OwnerName,
                    DurationSeconds = request.DurationSeconds,
                    Kind = kind,
                };
                _groups[key] = group;
            }

            // Inside a collection an item is labelled by its part; a single part shows the video title.
            var item = CreateItem(job, request.PartCount > 1 ? PartLabel(request) : request.Title);
            entry = (group, item);
            _items[job.Id] = entry;
            Update(item, job);
            Place(group.Items, item, i => _jobs[i.ItemId].Request.Page, i => i.ItemId);
            orderChanged = true;
        }
        else
        {
            Update(entry.Item, job);
        }

        UpdateGroupSize(entry.Group);
        if (orderChanged)
        {
            Place(Groups, entry.Group, GroupOrder, g => g.GroupId);
        }
    }

    private void RemoveItem(long id)
    {
        if (!_items.Remove(id, out var entry))
        {
            return;
        }
        var group = entry.Group;
        group.Items.Remove(entry.Item);
        if (group.Items.Count == 0)
        {
            Groups.Remove(group);
            _groups.Remove((group.Bvid, group.Kind));
            return;
        }
        UpdateGroupSize(group);
        Place(Groups, group, GroupOrder, g => g.GroupId);
    }

    /// <summary>A group sorts by its first item in the user's ordering.</summary>
    private long GroupOrder(DownloadGroup group) => group.Items.Min(i => _jobs[i.ItemId].Order);

    private static void UpdateGroupSize(DownloadGroup group) => group.TotalSize = group.Items.Sum(i => i.TotalSize);

    private static DownloadTask CreateItem(DownloadJob job, string title)
    {
        var request = job.Request;
        return new DownloadTask
        {
            ItemId = job.Id,
            Bvid = request.Bvid,
            Cid = request.Cid,
            Title = title,
            CoverUri = request.CoverUrl,
            UpId = request.OwnerMid,
            UpName = request.OwnerName,
            DurationSeconds = request.DurationSeconds,
            Kind = request.Kind.ToMediaKind(),
        };
    }

    private static void Update(DownloadTask task, DownloadJob job)
    {
        // A finished entry shows the size of the exported file, which differs from the transferred stream bytes.
        task.TotalSize = job.State == DownloadState.Completed && ExportedSize(job.OutputPath) is { } exported
            ? exported
            : job.TotalBytes;
        task.LoadedSize = job.LoadedBytes;
        task.ErrorMessage = job.State == DownloadState.Error ? job.Error : null;
        task.FilePath = job.OutputPath;
        task.Quality = job.ActualQuality;
        task.Status = job.State switch
        {
            DownloadState.Pending => DownloadStatus.Pending,
            DownloadState.Connecting => DownloadStatus.Connecting,
            DownloadState.Downloading => DownloadStatus.Downloading,
            DownloadState.Paused => DownloadStatus.Paused,
            DownloadState.Completed => DownloadStatus.Completed,
            DownloadState.Damaged => DownloadStatus.Damaged,
            _ => DownloadStatus.Error,
        };
    }

    private static long? ExportedSize(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }
        try
        {
            var file = new FileInfo(path);
            return file.Exists ? file.Length : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static string PartLabel(DownloadRequest request)
        => string.IsNullOrWhiteSpace(request.PartTitle) ? $"P{request.Page}" : $"P{request.Page} {request.PartTitle}";

    /// <summary>Inserts or moves <paramref name="item"/> so the list stays sorted by key, then id.</summary>
    private static void Place<T>(ObservableCollection<T> list, T item, Func<T, long> key, Func<T, long> id)
        where T : class
    {
        var itemKey = (key(item), id(item));
        var target = 0;
        foreach (var other in list)
        {
            if (!ReferenceEquals(other, item) && (key(other), id(other)).CompareTo(itemKey) < 0)
            {
                target++;
            }
        }
        var current = list.IndexOf(item);
        if (current < 0)
        {
            list.Insert(target, item);
        }
        else if (current != target)
        {
            list.Move(current, target);
        }
    }

    #endregion
}
