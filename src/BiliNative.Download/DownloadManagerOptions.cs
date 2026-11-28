namespace BiliNative.Download;

/// <summary>Configuration of a <see cref="DownloadManager"/>.</summary>
public sealed class DownloadManagerOptions
{
    /// <summary>JSON file that persists the job list.</summary>
    public required string IndexPath { get; init; }

    /// <summary>Current export folder; read when a job is created.</summary>
    public required Func<string> OutputDirectory { get; init; }

    /// <summary>Current audio-only export format; read when a job is created.</summary>
    public Func<AudioExportFormat> AudioFormat { get; init; } = static () => AudioExportFormat.M4a;

    /// <summary>Number of jobs transferred at the same time.</summary>
    public int ParallelCount { get; init; } = 1;

    public Action<string>? Log { get; init; }
}
