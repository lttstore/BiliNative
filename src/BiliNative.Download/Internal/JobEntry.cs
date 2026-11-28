namespace BiliNative.Download.Internal;

/// <summary>In-memory transfer state of one stream. Guarded by the manager lock.</summary>
internal sealed class StreamState
{
    public const int DefaultBlockSize = 8 * 1024 * 1024;

    private bool[] _done = [];

    public required StreamRole Role { get; init; }

    public required int StreamId { get; init; }

    public int CodecId { get; init; }

    public int BlockSize { get; private set; } = DefaultBlockSize;

    /// <summary>0 while unknown.</summary>
    public long Size { get; private set; }

    /// <summary>Bytes of completed blocks.</summary>
    public long DoneBytes { get; private set; }

    public int BlockCount => Size <= 0 ? 0 : (int)((Size + BlockSize - 1) / BlockSize);

    public bool IsComplete => Size > 0 && DoneBytes == Size;

    public string FileName => Role switch
    {
        StreamRole.Video => "video.m4s",
        StreamRole.Audio => "audio.m4s",
        _ => "video.mp4",
    };

    public bool IsDone(int block) => block < _done.Length && _done[block];

    public long BlockStart(int block) => (long)block * BlockSize;

    public int BlockLength(int block) => (int)Math.Min(BlockSize, Size - BlockStart(block));

    /// <summary>Sets the size and forgets every completed block.</summary>
    public void Reset(long size)
    {
        Size = size;
        BlockSize = DefaultBlockSize;
        _done = new bool[BlockCount];
        DoneBytes = 0;
    }

    public void MarkDone(int block)
    {
        if (block < _done.Length && !_done[block])
        {
            _done[block] = true;
            DoneBytes += BlockLength(block);
        }
    }

    public bool Matches(StreamState other) => Role == other.Role && StreamId == other.StreamId && CodecId == other.CodecId;

    public StreamRecord ToRecord() => new()
    {
        Role = Role,
        StreamId = StreamId,
        CodecId = CodecId,
        Size = Size,
        BlockSize = BlockSize,
        Completed = Enumerable.Range(0, _done.Length).Where(i => _done[i]).ToList(),
    };

    public static StreamState FromRecord(StreamRecord record)
    {
        var state = new StreamState { Role = record.Role, StreamId = record.StreamId, CodecId = record.CodecId };
        if (record.Size > 0 && record.BlockSize > 0)
        {
            state.Size = record.Size;
            state.BlockSize = record.BlockSize;
            state._done = new bool[state.BlockCount];
            foreach (var block in record.Completed)
            {
                state.MarkDone(block);
            }
        }

        return state;
    }
}

/// <summary>One running attempt of a job. Cancelled by pause, delete and dispose.</summary>
internal sealed class RunContext
{
    public CancellationTokenSource Cts { get; } = new();

    public CancellationToken Token => Cts.Token;

    public Task Task { get; set; } = Task.CompletedTask;

    /// <summary>The export is being moved into place; the run can no longer be paused.</summary>
    public bool Committing { get; set; }

    /// <summary>Routes of the current transfer, for the URL-expiry test hook.</summary>
    public RouteHolder? Routes { get; set; }
}

/// <summary>Mutable state of a job. Every member is guarded by the manager lock except <see cref="InFlightBytes"/>.</summary>
internal sealed class JobEntry
{
    private long _inFlightBytes;

    public required long Id { get; init; }

    public required DownloadRequest Request { get; init; }

    public DownloadState State { get; set; }

    public string? Error { get; set; }

    public required string OutputDirectory { get; init; }

    public AudioExportFormat AudioFormat { get; init; }

    public string? OutputPath { get; set; }

    public int ActualQuality { get; set; }

    public int Order { get; set; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset? CompletedAt { get; set; }

    public long FinishedBytes { get; set; }

    public List<StreamState> Streams { get; set; } = [];

    public RunContext? Run { get; set; }

    /// <summary>Progress changed since the last <see cref="DownloadManager.JobChanged"/>.</summary>
    public bool ProgressDirty { get; set; }

    /// <summary>Bytes received for blocks not yet complete.</summary>
    public long InFlightBytes => Interlocked.Read(ref _inFlightBytes);

    public string TempDirectory => Path.Combine(OutputDirectory, DownloadManager.TempFolderName, Id.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public bool IsFinished => State is DownloadState.Completed or DownloadState.Damaged;

    public void AddInFlight(long bytes) => Interlocked.Add(ref _inFlightBytes, bytes);

    public long TotalBytes()
    {
        if (IsFinished)
        {
            return FinishedBytes;
        }

        return Streams.Count > 0 && Streams.All(s => s.Size > 0) ? Streams.Sum(s => s.Size) : 0;
    }

    public long LoadedBytes()
    {
        if (IsFinished)
        {
            return FinishedBytes;
        }

        // Partially received blocks count only while they are being received; a stopped run discards them.
        var total = TotalBytes();
        var inFlight = State is DownloadState.Connecting or DownloadState.Downloading ? Math.Max(0, InFlightBytes) : 0;
        var loaded = Streams.Sum(s => s.DoneBytes) + inFlight;
        return total > 0 ? Math.Min(loaded, total) : loaded;
    }

    public DownloadJob Snapshot() => new()
    {
        Id = Id,
        Request = Request,
        State = State,
        LoadedBytes = LoadedBytes(),
        TotalBytes = TotalBytes(),
        Error = State == DownloadState.Error ? Error : null,
        OutputDirectory = OutputDirectory,
        AudioFormat = AudioFormat,
        OutputPath = OutputPath,
        ActualQuality = ActualQuality,
        Order = Order,
        CreatedAt = CreatedAt,
        CompletedAt = CompletedAt,
    };

    public JobRecord ToRecord() => new()
    {
        Id = Id,
        Request = Request,
        State = State,
        Error = Error,
        OutputDirectory = OutputDirectory,
        AudioFormat = AudioFormat,
        OutputPath = OutputPath,
        ActualQuality = ActualQuality,
        Order = Order,
        CreatedAt = CreatedAt,
        CompletedAt = CompletedAt,
        FinishedBytes = FinishedBytes,
        Streams = Streams.Select(s => s.ToRecord()).ToList(),
    };

    public static JobEntry FromRecord(JobRecord record) => new()
    {
        Id = record.Id,
        Request = record.Request,
        State = record.State,
        Error = record.Error,
        OutputDirectory = record.OutputDirectory,
        AudioFormat = record.AudioFormat,
        OutputPath = record.OutputPath,
        ActualQuality = record.ActualQuality,
        Order = record.Order,
        CreatedAt = record.CreatedAt,
        CompletedAt = record.CompletedAt,
        FinishedBytes = record.FinishedBytes,
        Streams = record.Streams.Select(StreamState.FromRecord).ToList(),
    };
}
