using BiliNative.Network.Media;

namespace BiliNative.Network.Cdn;

/// <summary>Where a candidate host came from, in benchmark priority order.</summary>
public enum CdnCandidateSource
{
    /// <summary>The host the current playback uses.</summary>
    Current,

    /// <summary>Issued by the current playurl response (base or backup URL).</summary>
    Playurl,

    /// <summary>User-defined (<see cref="CdnOptions.CustomHosts"/>).</summary>
    Custom,

    /// <summary>Built-in seed (<see cref="CdnOptions.BuiltinHosts"/>).</summary>
    Builtin,

    /// <summary>Learned from earlier playurl responses and benchmarks.</summary>
    Learned,
}

/// <summary>A candidate host and whether it can be used for the current streams.</summary>
/// <param name="Host">Lowercase host name.</param>
/// <param name="Source">First source that contributed the host.</param>
/// <param name="Kind">Host classification.</param>
/// <param name="Rewritable">True for <c>*.bilivideo.com</c> mirrors that accept host-swapped URLs.</param>
/// <param name="ExcludedReason">Why the host is never benchmarked or routed to; null when eligible.</param>
/// <param name="Label">Display label (built-in hosts), otherwise null.</param>
public sealed record CdnCandidate(
    string Host,
    CdnCandidateSource Source,
    StreamHostKind Kind,
    bool Rewritable,
    string? ExcludedReason,
    string? Label = null)
{
    public bool IsEligible => ExcludedReason is null;
}

public enum CdnBenchmarkStage
{
    /// <summary>Stage 1: 128 KB from the start of the video track.</summary>
    Quick,

    /// <summary>Stage 2: 1 MB right after the stage 1 range.</summary>
    Sustained,
}

/// <summary>One probe of a host on the real video track. Mbps includes the time to first byte.</summary>
public sealed record CdnBenchmarkResult
{
    public required string Host { get; init; }

    public CdnBenchmarkStage Stage { get; init; }

    public CdnCandidateSource Source { get; init; }

    public bool Ok { get; init; }

    /// <summary>HTTP status, 0 when no response arrived.</summary>
    public int StatusCode { get; init; }

    public long Bytes { get; init; }

    public double Mbps { get; init; }

    /// <summary>Request start to response headers.</summary>
    public double TtfbMs { get; init; }

    /// <summary>Request start to last byte read.</summary>
    public double DurationMs { get; init; }

    /// <summary>Stage 1 throughput of a stage 2 result.</summary>
    public double? QuickMbps { get; init; }

    /// <summary>Stage 1 TTFB of a stage 2 result.</summary>
    public double? QuickTtfbMs { get; init; }

    /// <summary>True when the probed URL was issued by playurl, false when it was host-swapped.</summary>
    public bool IssuedUrl { get; init; }

    /// <summary>Host that finally answered, after redirects.</summary>
    public string? FinalHost { get; init; }

    /// <summary>Failure reason; null when <see cref="Ok"/>.</summary>
    public string? Error { get; init; }

    public DateTimeOffset MeasuredAt { get; init; }
}

/// <summary>How the current route was chosen.</summary>
public enum CdnDecision
{
    /// <summary><see cref="CdnMode.Off"/>: issued URLs.</summary>
    Off,

    /// <summary><see cref="CdnMode.Pinned"/>.</summary>
    Pinned,

    /// <summary>Fresh cached automatic result, no network.</summary>
    Cached,

    /// <summary>Cached result past its soft TTL (or measured by stage 1 only); a background refresh is recommended.</summary>
    CachedStale,

    /// <summary>Cold-start stage 1 probe inside the startup budget.</summary>
    Probed,

    /// <summary>Issued URLs because nothing better was known in time.</summary>
    Origin,

    /// <summary>The host the playback was already on, kept across a change of streams.</summary>
    Kept,

    /// <summary>A full benchmark picked the host.</summary>
    Benchmark,

    /// <summary>Stall recovery or a failed host moved playback here.</summary>
    Recovery,

    /// <summary>Selected via <see cref="CdnPlaybackSession.SwitchTo"/>.</summary>
    Manual,
}

/// <summary>Video and audio URLs on one host, ready for the player.</summary>
public sealed record CdnRoute
{
    /// <summary>Host serving <see cref="VideoUrl"/>.</summary>
    public required string Host { get; init; }

    public required string VideoUrl { get; init; }

    public string? AudioUrl { get; init; }

    /// <summary>True when these are the playurl base URLs unchanged.</summary>
    public bool IsOrigin { get; init; }

    /// <summary>True when at least one URL was produced by a host swap rather than issued by playurl.</summary>
    public bool Rewritten { get; init; }

    /// <summary>True when audio could not be served by <see cref="Host"/> and stays on its issued base URL.</summary>
    public bool AudioOnOrigin { get; init; }

    /// <summary>Best known measurement of <see cref="Host"/>, if any.</summary>
    public CdnBenchmarkResult? Benchmark { get; init; }
}

/// <summary>Outcome of <see cref="CdnPlaybackSession.ReportStall"/>.</summary>
public enum CdnStallAction
{
    /// <summary>Moved to another measured host; reload the player with <see cref="CdnStallDecision.Route"/>.</summary>
    Switched,

    /// <summary>No other measured host is left; moved to the issued URLs. Re-benchmark if <see cref="CdnStallDecision.RetryBenchmark"/>.</summary>
    FellBackToOrigin,

    /// <summary>Too soon after the previous report; ask again after <see cref="CdnStallDecision.RetryAfter"/>.</summary>
    Cooldown,

    /// <summary>A benchmark is running; ask again after <see cref="CdnStallDecision.RetryAfter"/>.</summary>
    BenchmarkRunning,

    /// <summary>Not in <see cref="CdnMode.Auto"/>; nothing changes.</summary>
    Inactive,

    /// <summary>Already on the issued URLs and nothing else is known.</summary>
    NoAlternative,
}

/// <summary>Result of a stall report.</summary>
public sealed record CdnStallDecision(
    CdnStallAction Action,
    CdnRoute? Route,
    string? FromHost,
    TimeSpan RetryAfter,
    bool RetryBenchmark,
    int RecoveryCount)
{
    /// <summary>True when the player must reload with <see cref="Route"/>.</summary>
    public bool Switched => Action is CdnStallAction.Switched or CdnStallAction.FellBackToOrigin;
}

/// <summary>Result of <see cref="CdnPlaybackSession.RefreshAsync"/>.</summary>
/// <param name="Recommended">Best route after the benchmark.</param>
/// <param name="Changed">True when <see cref="CdnPlaybackSession.Current"/> was moved to <paramref name="Recommended"/>.</param>
/// <param name="Results">Merged, ranked results of the session.</param>
public sealed record CdnRefreshOutcome(CdnRoute Recommended, bool Changed, IReadOnlyList<CdnBenchmarkResult> Results);

/// <summary>Latest benchmark results across sessions, for a manual host picker.</summary>
public sealed record CdnBenchmarkSnapshot(
    DateTimeOffset At,
    string? BestHost,
    IReadOnlyList<CdnBenchmarkResult> Results,
    IReadOnlyList<CdnCandidate> Candidates);
