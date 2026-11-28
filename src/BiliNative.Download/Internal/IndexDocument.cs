using System.Text.Json.Serialization;

namespace BiliNative.Download.Internal;

/// <summary>Which temp file of a job a stream is written to.</summary>
internal enum StreamRole
{
    /// <summary>DASH video track (<c>video.m4s</c>).</summary>
    Video,

    /// <summary>DASH audio track (<c>audio.m4s</c>).</summary>
    Audio,

    /// <summary>Single progressive MP4 segment (<c>video.mp4</c>), used when the server offers no DASH.</summary>
    Progressive,
}

/// <summary>Root of the persisted job list.</summary>
internal sealed class IndexDocument
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;

    public long NextId { get; set; } = 1;

    public List<JobRecord> Jobs { get; set; } = [];
}

/// <summary>Persisted form of one job.</summary>
internal sealed class JobRecord
{
    public long Id { get; set; }

    public required DownloadRequest Request { get; set; }

    public DownloadState State { get; set; }

    public string? Error { get; set; }

    public required string OutputDirectory { get; set; }

    public AudioExportFormat AudioFormat { get; set; }

    public string? OutputPath { get; set; }

    public int ActualQuality { get; set; }

    public int Order { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>Total size of a finished job (the streams are dropped once exported).</summary>
    public long FinishedBytes { get; set; }

    public List<StreamRecord> Streams { get; set; } = [];
}

/// <summary>
/// Persisted transfer state of one stream: the identity of the stream being downloaded and the blocks already
/// written to its temp file.
/// </summary>
internal sealed class StreamRecord
{
    public StreamRole Role { get; set; }

    /// <summary>DASH id (qn for video, audio id for audio) or the qn of a progressive segment.</summary>
    public int StreamId { get; set; }

    /// <summary>Video codec id; 0 for audio and progressive streams.</summary>
    public int CodecId { get; set; }

    /// <summary>Total size in bytes; 0 until the first ranged response reported it.</summary>
    public long Size { get; set; }

    public int BlockSize { get; set; }

    /// <summary>Indexes of blocks completely written to the temp file.</summary>
    public List<int> Completed { get; set; } = [];
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(IndexDocument))]
internal sealed partial class DownloadJsonContext : JsonSerializerContext
{
}
