using System.Text.Json;
using System.Threading.Channels;
using BiliNative.Download.Internal;
using BiliNative.Network;
using BiliNative.Network.Cdn;

namespace BiliNative.Download;

/// <summary>
/// Persistent download queue: resolves DASH streams, transfers them with resumable ranged requests over the CDN node
/// chosen by <see cref="CdnOptimizer"/>, and exports MP4 (video) or M4A / MP3 (audio only). All members are
/// thread-safe; events fire on pool threads.
/// </summary>
public sealed partial class DownloadManager : IAsyncDisposable
{
    /// <summary>Hidden folder inside the export folder that holds the temp files of unfinished jobs.</summary>
    internal const string TempFolderName = ".downloading";

    private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan SaveDebounce = TimeSpan.FromSeconds(1);

    private readonly BiliClient _client;
    private readonly CdnOptimizer _cdn;
    private readonly DownloadManagerOptions _options;
    private readonly object _lock = new();
    private readonly List<JobEntry> _jobs = [];
    private readonly Channel<Action> _events = Channel.CreateUnbounded<Action>(new UnboundedChannelOptions { SingleReader = true });
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Task _eventLoop;
    private Task _tickLoop = Task.CompletedTask;
    private MediaHttp? _http;
    private long _nextId = 1;
    private int _parallelCount;
    private bool _initialized;
    private bool _disposed;
    private DateTimeOffset? _dirtySince;
    private int _saveQueued;

    public DownloadManager(BiliClient client, CdnOptimizer cdn, DownloadManagerOptions options)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(cdn);
        ArgumentNullException.ThrowIfNull(options);
        _client = client;
        _cdn = cdn;
        _options = options;
        _parallelCount = Math.Max(1, options.ParallelCount);
        _eventLoop = Task.Run(DispatchEventsAsync);
    }

    /// <summary>A job was added or changed. Progress updates are throttled; state changes are reported at once.</summary>
    public event EventHandler<DownloadJob>? JobChanged;

    /// <summary>A job was deleted (argument: job id).</summary>
    public event EventHandler<long>? JobRemoved;

    /// <summary>All jobs ordered by <see cref="DownloadJob.Order"/>.</summary>
    public IReadOnlyList<DownloadJob> Jobs
    {
        get
        {
            lock (_lock)
            {
                return _jobs.OrderBy(j => j.Order).Select(j => j.Snapshot()).ToList();
            }
        }
    }

    /// <summary>Number of jobs transferred at the same time (at least 1).</summary>
    public int ParallelCount
    {
        get
        {
            lock (_lock)
            {
                return _parallelCount;
            }
        }

        set
        {
            lock (_lock)
            {
                _parallelCount = Math.Max(1, value);
                PumpLocked();
            }
        }
    }

    /// <summary>HTTP stack used for media transfers; set before <see cref="InitializeAsync"/>.</summary>
    internal MediaTransport Transport { get; set; } = MediaTransport.Dedicated;

    /// <summary>Test hook: called with the temp stream files once a transfer completed, before the export.</summary>
    internal Action<long, IReadOnlyList<string>>? TransferCompletedHook { get; set; }

    /// <summary>Test hook: statistics of each finished transfer run.</summary>
    internal Action<TransferStats>? TransferStatsHook { get; set; }

    /// <summary>
    /// Loads the persisted jobs. Jobs that were queued or running when the app closed are queued again; completed jobs
    /// whose file is gone become <see cref="DownloadState.Damaged"/>. Call once before any other member.
    /// </summary>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var document = await LoadIndexAsync(cancellationToken).ConfigureAwait(false);
        lock (_lock)
        {
            if (_initialized)
            {
                throw new InvalidOperationException("The download manager is already initialized.");
            }

            ObjectDisposedException.ThrowIf(_disposed, this);
            var changed = false;
            foreach (var record in document?.Jobs ?? [])
            {
                if (_jobs.Any(j => j.Id == record.Id))
                {
                    continue;
                }

                var entry = JobEntry.FromRecord(record);
                var state = entry.State switch
                {
                    DownloadState.Connecting or DownloadState.Downloading => DownloadState.Pending,
                    DownloadState.Completed when !File.Exists(entry.OutputPath) => DownloadState.Damaged,
                    DownloadState.Damaged when File.Exists(entry.OutputPath) => DownloadState.Completed,
                    _ => entry.State,
                };
                changed |= state != entry.State;
                entry.State = state;
                _jobs.Add(entry);
            }

            _nextId = Math.Max(document?.NextId ?? 1, _jobs.Count == 0 ? 1 : _jobs.Max(j => j.Id) + 1);
            _http = MediaHttp.Create(Transport, _client.Http);
            _initialized = true;
            _tickLoop = Task.Run(TickAsync);
            Log($"loaded {_jobs.Count} jobs, media transport {Transport}");
            if (changed)
            {
                MarkDirtyLocked(immediate: true);
            }

            PumpLocked();
        }
    }

    public DownloadJob? Find(long id)
    {
        lock (_lock)
        {
            return FindLocked(id)?.Snapshot();
        }
    }

    /// <summary>True when a job (in any state) exists for the part and kind.</summary>
    public bool Contains(long cid, DownloadKind kind)
    {
        lock (_lock)
        {
            return _jobs.Any(j => j.Request.Cid == cid && j.Request.Kind == kind);
        }
    }

    /// <summary>Queues new jobs at the end; requests whose part and kind already have a job are skipped.</summary>
    /// <returns>The jobs created.</returns>
    public IReadOnlyList<DownloadJob> Enqueue(IEnumerable<DownloadRequest> requests)
    {
        ArgumentNullException.ThrowIfNull(requests);
        var outputDirectory = _options.OutputDirectory();
        var audioFormat = _options.AudioFormat();
        var created = new List<DownloadJob>();
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var order = _jobs.Count == 0 ? 0 : _jobs.Max(j => j.Order);
            foreach (var request in requests)
            {
                ArgumentNullException.ThrowIfNull(request);
                if (_jobs.Any(j => j.Request.Cid == request.Cid && j.Request.Kind == request.Kind))
                {
                    continue;
                }

                var entry = new JobEntry
                {
                    Id = _nextId++,
                    Request = request,
                    State = DownloadState.Pending,
                    OutputDirectory = outputDirectory,
                    AudioFormat = audioFormat,
                    Order = ++order,
                    CreatedAt = DateTimeOffset.Now,
                };
                _jobs.Add(entry);
                EmitLocked(entry);
                created.Add(entry.Snapshot());
            }

            if (created.Count > 0)
            {
                MarkDirtyLocked(immediate: true);
                PumpLocked();
            }
        }

        return created;
    }

    public void Pause(long id)
    {
        RunContext? cancel = null;
        lock (_lock)
        {
            if (FindLocked(id) is { } entry)
            {
                cancel = PauseLocked(entry);
            }
        }

        cancel?.Cts.Cancel();
    }

    /// <summary>Queues a paused, failed or damaged job again; a damaged job is downloaded from scratch.</summary>
    public void Start(long id)
    {
        lock (_lock)
        {
            if (FindLocked(id) is { } entry)
            {
                StartLocked(entry);
                PumpLocked();
            }
        }
    }

    public void PauseAll()
    {
        var cancel = new List<RunContext>();
        lock (_lock)
        {
            foreach (var entry in _jobs.OrderByDescending(j => j.Order))
            {
                if (PauseLocked(entry) is { } run)
                {
                    cancel.Add(run);
                }
            }
        }

        foreach (var run in cancel)
        {
            run.Cts.Cancel();
        }
    }

    public void StartAll()
    {
        lock (_lock)
        {
            foreach (var entry in _jobs.Where(j => !j.IsFinished).OrderBy(j => j.Order))
            {
                StartLocked(entry);
            }

            PumpLocked();
        }
    }

    /// <summary>
    /// Deletes a job and its temporary files; with <paramref name="deleteOutput"/> the exported file is moved to the
    /// Recycle Bin.
    /// </summary>
    public async Task DeleteAsync(long id, bool deleteOutput = true)
    {
        JobEntry? entry;
        RunContext? run;
        lock (_lock)
        {
            entry = FindLocked(id);
            if (entry is null)
            {
                return;
            }

            _jobs.Remove(entry);
            run = entry.Run;
            MarkDirtyLocked(immediate: true);
        }

        if (run is not null)
        {
            run.Cts.Cancel();
            await AwaitQuietlyAsync(run.Task).ConfigureAwait(false);
        }

        RemoveTempDirectory(entry);
        string? outputPath;
        lock (_lock)
        {
            outputPath = entry.OutputPath;
        }

        if (deleteOutput && !string.IsNullOrEmpty(outputPath))
        {
            await Task.Run(() => RecycleOutput(entry.Request, outputPath)).ConfigureAwait(false);
        }

        Log($"job {id} deleted{(deleteOutput ? " with its export" : string.Empty)}");
        _events.Writer.TryWrite(() => JobRemoved?.Invoke(this, id));
        lock (_lock)
        {
            PumpLocked();
        }
    }

    /// <summary>Gives the listed jobs consecutive orders in the listed sequence, within the order slots they already hold.</summary>
    public void Reorder(IReadOnlyList<long> orderedIds)
    {
        ArgumentNullException.ThrowIfNull(orderedIds);
        lock (_lock)
        {
            var entries = orderedIds.Distinct().Select(FindLocked).OfType<JobEntry>().ToList();
            var slots = entries.Select(e => e.Order).Order().ToList();
            var changed = false;
            for (var i = 0; i < entries.Count; i++)
            {
                if (entries[i].Order != slots[i])
                {
                    entries[i].Order = slots[i];
                    EmitLocked(entries[i]);
                    changed = true;
                }
            }

            if (changed)
            {
                MarkDirtyLocked(immediate: true);
                PumpLocked();
            }
        }
    }

    /// <summary>Writes the job list now.</summary>
    public Task FlushAsync() => SaveAsync();

    /// <summary>Stops transfers (keeping their progress for the next start) and writes the job list.</summary>
    public async ValueTask DisposeAsync()
    {
        List<RunContext> runs;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            runs = _jobs.Select(j => j.Run).OfType<RunContext>().ToList();
        }

        foreach (var run in runs)
        {
            run.Cts.Cancel();
        }

        foreach (var run in runs)
        {
            await AwaitQuietlyAsync(run.Task).ConfigureAwait(false);
        }

        await _lifetime.CancelAsync().ConfigureAwait(false);
        await AwaitQuietlyAsync(_tickLoop).ConfigureAwait(false);
        if (_initialized)
        {
            await SaveAsync().ConfigureAwait(false);
        }

        _events.Writer.TryComplete();
        await AwaitQuietlyAsync(_eventLoop).ConfigureAwait(false);
        _http?.Dispose();
    }

    /// <summary>Test hook: breaks the signature of the URLs the job currently transfers from, as if they had expired.</summary>
    internal bool ExpireUrlsForTest(long id)
    {
        lock (_lock)
        {
            if (FindLocked(id)?.Run?.Routes?.Current is { } routes)
            {
                routes.Mangled = true;
                return true;
            }

            return false;
        }
    }

    private JobEntry? FindLocked(long id) => _jobs.FirstOrDefault(j => j.Id == id);

    /// <summary>Returns the run to cancel once the lock is released.</summary>
    private RunContext? PauseLocked(JobEntry entry)
    {
        if (entry.State is not (DownloadState.Pending or DownloadState.Connecting or DownloadState.Downloading))
        {
            return null;
        }

        var run = entry.Run;
        if (run is { Committing: true })
        {
            return null;
        }

        entry.State = DownloadState.Paused;
        EmitLocked(entry);
        MarkDirtyLocked(immediate: true);
        return run;
    }

    private void StartLocked(JobEntry entry)
    {
        switch (entry.State)
        {
            case DownloadState.Paused or DownloadState.Error:
                break;
            case DownloadState.Damaged:
                entry.Streams = [];
                entry.OutputPath = null;
                entry.CompletedAt = null;
                entry.FinishedBytes = 0;
                entry.ActualQuality = 0;
                break;
            default:
                return;
        }

        entry.State = DownloadState.Pending;
        entry.Error = null;
        EmitLocked(entry);
        MarkDirtyLocked(immediate: true);
    }

    /// <summary>Starts pending jobs in queue order while fewer than <see cref="ParallelCount"/> are transferring.</summary>
    private void PumpLocked()
    {
        if (!_initialized || _disposed)
        {
            return;
        }

        var running = _jobs.Count(j => j.Run is not null && j.State is DownloadState.Connecting or DownloadState.Downloading);
        foreach (var entry in _jobs.Where(j => j.State == DownloadState.Pending && j.Run is null).OrderBy(j => j.Order).ToList())
        {
            if (running >= _parallelCount)
            {
                break;
            }

            var run = new RunContext();
            entry.Run = run;
            entry.State = DownloadState.Connecting;
            entry.Error = null;
            EmitLocked(entry);
            MarkDirtyLocked(immediate: true);
            run.Task = Task.Run(() => RunJobAsync(entry, run));
            running++;
        }
    }

    private void EmitLocked(JobEntry entry)
    {
        entry.ProgressDirty = false;
        var snapshot = entry.Snapshot();
        _events.Writer.TryWrite(() => JobChanged?.Invoke(this, snapshot));
    }

    /// <summary>Applies a state change made by a run, unless the run was cancelled or replaced meanwhile.</summary>
    private bool TrySetState(JobEntry entry, RunContext run, DownloadState state, string? error = null)
    {
        lock (_lock)
        {
            if (entry.Run != run || run.Token.IsCancellationRequested)
            {
                return false;
            }

            if (entry.State != state || entry.Error != error)
            {
                entry.State = state;
                entry.Error = error;
                EmitLocked(entry);
                MarkDirtyLocked(immediate: true);
            }

            return true;
        }
    }

    private async Task DispatchEventsAsync()
    {
        await foreach (var action in _events.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Log($"event handler failed ({ex.GetType().Name}: {ex.Message})");
            }
        }
    }

    /// <summary>Publishes throttled progress and performs debounced saves.</summary>
    private async Task TickAsync()
    {
        using var timer = new PeriodicTimer(TickInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(_lifetime.Token).ConfigureAwait(false))
            {
                var save = false;
                lock (_lock)
                {
                    foreach (var entry in _jobs)
                    {
                        if (entry.ProgressDirty && entry.Run is not null && entry.State is DownloadState.Connecting or DownloadState.Downloading)
                        {
                            EmitLocked(entry);
                        }
                    }

                    save = _dirtySince is { } since && DateTimeOffset.UtcNow - since >= SaveDebounce;
                }

                if (save)
                {
                    QueueSave();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Disposed.
        }
    }

    private void MarkDirtyLocked(bool immediate)
    {
        if (immediate)
        {
            QueueSave();
        }
        else
        {
            _dirtySince ??= DateTimeOffset.UtcNow;
        }
    }

    private void QueueSave()
    {
        if (_initialized && Interlocked.Exchange(ref _saveQueued, 1) == 0)
        {
            _ = Task.Run(SaveAsync);
        }
    }

    private async Task SaveAsync()
    {
        if (!_initialized)
        {
            return;
        }

        await _saveGate.WaitAsync().ConfigureAwait(false);
        try
        {
            // Reset before taking the snapshot: a later change queues another write instead of being lost.
            Interlocked.Exchange(ref _saveQueued, 0);
            byte[] json;
            lock (_lock)
            {
                _dirtySince = null;
                var document = new IndexDocument { NextId = _nextId, Jobs = _jobs.OrderBy(j => j.Order).Select(j => j.ToRecord()).ToList() };
                json = JsonSerializer.SerializeToUtf8Bytes(document, DownloadJsonContext.Default.IndexDocument);
            }

            var path = Path.GetFullPath(_options.IndexPath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            await File.WriteAllBytesAsync(temp, json).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            Log($"saving the job list failed ({ex.GetType().Name}: {ex.Message})");
        }
        finally
        {
            _saveGate.Release();
        }
    }

    private async Task<IndexDocument?> LoadIndexAsync(CancellationToken cancellationToken)
    {
        var path = Path.GetFullPath(_options.IndexPath);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
            return await JsonSerializer.DeserializeAsync(stream, DownloadJsonContext.Default.IndexDocument, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            // Keep the unreadable file for inspection; the list starts empty.
            Log($"job list unreadable ({ex.Message}); kept as {Path.GetFileName(path)}.corrupt");
            File.Copy(path, path + ".corrupt", overwrite: true);
            return null;
        }
    }

    private void RecycleOutput(DownloadRequest request, string outputPath)
    {
        try
        {
            if (!RecycleBin.MoveToRecycleBin(outputPath))
            {
                Log("moving the export to the Recycle Bin failed");
                return;
            }

            var folder = Path.GetDirectoryName(outputPath);
            if (request.PartCount > 1 && folder is not null && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"removing the export failed ({ex.GetType().Name})");
        }
    }

    private void Log(string message) => _options.Log?.Invoke("download: " + message);

    private static async Task AwaitQuietlyAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Outcome already reported by the task itself.
        }
    }
}

/// <summary>Statistics of one transfer run of a job.</summary>
internal sealed record TransferStats(long JobId, long FetchedBytes, long TotalBytes, long ResumedBytes, TimeSpan Elapsed, MediaTransport Transport);
