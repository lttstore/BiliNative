namespace BiliNative.Download;

/// <summary>What a job fetches.</summary>
public enum DownloadKind
{
    /// <summary>Video and audio, exported as one MP4.</summary>
    Video,

    /// <summary>The audio stream only, exported as M4A or MP3.</summary>
    AudioOnly,
}

/// <summary>File format of audio-only exports.</summary>
public enum AudioExportFormat
{
    /// <summary>The original AAC stream in an M4A container (no re-encoding).</summary>
    M4a,

    /// <summary>Re-encoded to MP3 with the Windows encoder.</summary>
    Mp3,
}

/// <summary>Life cycle of a job. Remuxing and transcoding after the transfer report <see cref="Downloading"/>.</summary>
public enum DownloadState
{
    /// <summary>Queued; starts when a parallel slot is free.</summary>
    Pending,

    /// <summary>Resolving stream URLs and sizes.</summary>
    Connecting,

    Downloading,

    Paused,

    Completed,

    Error,

    /// <summary>Completed earlier, but the exported file no longer exists.</summary>
    Damaged,
}

/// <summary>Everything needed to create a job, captured from the video detail when the user confirms the download.</summary>
public sealed record DownloadRequest
{
    public required string Bvid { get; init; }

    public long Aid { get; init; }

    public required long Cid { get; init; }

    /// <summary>1-based part number.</summary>
    public int Page { get; init; } = 1;

    /// <summary>Number of parts of the video; more than one puts the export in a folder named after the video.</summary>
    public int PartCount { get; init; } = 1;

    /// <summary>Title of the part (分P标题).</summary>
    public string? PartTitle { get; init; }

    /// <summary>Title of the video.</summary>
    public required string Title { get; init; }

    /// <summary>Cover image URL (JPEG), embedded into the export.</summary>
    public string? CoverUrl { get; init; }

    public long OwnerMid { get; init; }

    public string? OwnerName { get; init; }

    /// <summary>Duration of the part in seconds.</summary>
    public int DurationSeconds { get; init; }

    public DownloadKind Kind { get; init; }

    /// <summary>Requested video quality (qn); the best stream at or below it is downloaded. Ignored for audio-only jobs.</summary>
    public int Quality { get; init; } = 80;
}

/// <summary>Immutable snapshot of a job as last reported by <see cref="DownloadManager"/>.</summary>
public sealed record DownloadJob
{
    public required long Id { get; init; }

    public required DownloadRequest Request { get; init; }

    public DownloadState State { get; init; }

    /// <summary>Bytes transferred so far over all streams of the job.</summary>
    public long LoadedBytes { get; init; }

    /// <summary>Total bytes of all streams of the job; 0 until the sizes are known.</summary>
    public long TotalBytes { get; init; }

    /// <summary>Short user-facing reason of <see cref="DownloadState.Error"/>.</summary>
    public string? Error { get; init; }

    /// <summary>Folder the export is written to, fixed when the job is created.</summary>
    public required string OutputDirectory { get; init; }

    /// <summary>Format of an audio-only export, fixed when the job is created.</summary>
    public AudioExportFormat AudioFormat { get; init; }

    /// <summary>Full path of the exported file once completed.</summary>
    public string? OutputPath { get; init; }

    /// <summary>Quality (qn) actually downloaded; 0 for audio-only jobs or before the streams are resolved.</summary>
    public int ActualQuality { get; init; }

    /// <summary>Position in the user's ordering (queue order for unfinished jobs, display order for completed ones).</summary>
    public int Order { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset? CompletedAt { get; init; }

    public bool IsFinished => State is DownloadState.Completed or DownloadState.Damaged;
}
