namespace BiliNative.Network.Cdn;

/// <summary>How stream URLs are routed.</summary>
public enum CdnMode
{
    /// <summary>Pick the fastest measured mirror; cached results are used immediately, cold starts run a budgeted probe.</summary>
    Auto,

    /// <summary>Always use <see cref="CdnOptions.PinnedHost"/>; no benchmarking.</summary>
    Pinned,

    /// <summary>Use the URLs exactly as issued by playurl.</summary>
    Off,
}

/// <summary>
/// How long an automatic result is trusted. Younger than <see cref="SoftTtl"/>: used as is. Between the two: used
/// immediately, but a background re-benchmark is recommended. Older than <see cref="HardTtl"/>: discarded.
/// </summary>
public sealed record CdnRefreshPolicy(string Name, TimeSpan SoftTtl, TimeSpan HardTtl)
{
    public static CdnRefreshPolicy Frequent { get; } = new("frequent", TimeSpan.FromMinutes(30), TimeSpan.FromHours(1));

    public static CdnRefreshPolicy Balanced { get; } = new("balanced", TimeSpan.FromMinutes(90), TimeSpan.FromHours(2));

    public static CdnRefreshPolicy Economy { get; } = new("economy", TimeSpan.FromHours(6), TimeSpan.FromHours(12));
}

/// <summary>A built-in cold-start mirror.</summary>
public sealed record CdnBuiltinHost(string Host, string Label);

/// <summary>Tunables of <see cref="CdnOptimizer"/>. Defaults follow Bili CDN Switcher 1.8.4.</summary>
public sealed record CdnOptions
{
    /// <summary>Default seed mirrors (all <c>*.bilivideo.com</c> UPOS mirrors).</summary>
    public static IReadOnlyList<CdnBuiltinHost> DefaultBuiltinHosts { get; } =
    [
        new("upos-sz-mirrorcos.bilivideo.com", "COS"),
        new("upos-sz-mirrorhw.bilivideo.com", "华为云"),
        new("upos-tf-all-hw.bilivideo.com", "华为通用"),
        new("upos-tf-all-tx.bilivideo.com", "腾讯通用"),
        new("upos-sz-mirrorali.bilivideo.com", "阿里云"),
        new("upos-sz-mirroraliov.bilivideo.com", "阿里海外"),
        new("upos-sz-mirrorcosov.bilivideo.com", "COS 海外"),
        new("upos-sz-mirrorhwov.bilivideo.com", "华为海外"),
    ];

    public CdnMode Mode { get; init; } = CdnMode.Auto;

    /// <summary>Target of <see cref="CdnMode.Pinned"/>; must be a <c>*.bilivideo.com</c> mirror or a host issued by playurl.</summary>
    public string? PinnedHost { get; init; }

    /// <summary>Extra user-defined <c>*.bilivideo.com</c> candidates.</summary>
    public IReadOnlyList<string> CustomHosts { get; init; } = [];

    /// <summary>Hosts never benchmarked, auto-selected or used for recovery.</summary>
    public IReadOnlyList<string> DisabledHosts { get; init; } = [];

    public IReadOnlyList<CdnBuiltinHost> BuiltinHosts { get; init; } = DefaultBuiltinHosts;

    public CdnRefreshPolicy RefreshPolicy { get; init; } = CdnRefreshPolicy.Balanced;

    /// <summary>
    /// Also benchmark and route to non-bilivideo hosts that playurl itself issued (for example
    /// <c>upos-hz-mirrorakam.akamaized.net</c> outside mainland China). Such hosts are used only with their own
    /// signed URLs, never as a host-swap target.
    /// </summary>
    public bool AllowIssuedThirdPartyHosts { get; init; } = true;

    /// <summary>Stage 1 ("quick") sample size.</summary>
    public int QuickSampleBytes { get; init; } = 128 * 1024;

    public TimeSpan QuickTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public int QuickConcurrency { get; init; } = 2;

    /// <summary>Stage 2 ("sustained") sample size, read right after the stage 1 range.</summary>
    public int SustainedSampleBytes { get; init; } = 1024 * 1024;

    public TimeSpan SustainedTimeout { get; init; } = TimeSpan.FromSeconds(9);

    public int SustainedConcurrency { get; init; } = 1;

    /// <summary>How many of the fastest stage 1 hosts enter stage 2.</summary>
    public int SustainedFinalists { get; init; } = 3;

    /// <summary>Candidates per benchmark round.</summary>
    public int MaxBenchmarkHosts { get; init; } = 8;

    /// <summary>A different host must be this much faster than the previous automatic choice before switching.</summary>
    public double MinimumImprovementRatio { get; init; } = 0.15;

    /// <summary>
    /// Cold-start budget: with no usable cached result, stage 1 probes run in parallel for at most this long before
    /// playback starts. <see cref="TimeSpan.Zero"/> starts on the issued URLs immediately and probes in the background.
    /// </summary>
    public TimeSpan StartupProbeBudget { get; init; } = TimeSpan.FromMilliseconds(1000);

    /// <summary>The cold-start probe returns as soon as this many hosts have succeeded (they finish fastest-first).</summary>
    public int StartupProbeQuorum { get; init; } = 3;

    /// <summary>Parallel cold-start probes; equal-sized parallel probes complete in score order.</summary>
    public int StartupProbeConcurrency { get; init; } = 8;

    public int MaxLearnedHosts { get; init; } = 24;

    public TimeSpan HostHealthTtl { get; init; } = TimeSpan.FromDays(30);

    /// <summary>Recently stalled hosts avoided when a recovery re-benchmark picks a new host.</summary>
    public int RecentStallHostLimit { get; init; } = 3;

    /// <summary>Minimum time between two stall reports, so one stall never rotates through several hosts.</summary>
    public TimeSpan MinimumRecoveryInterval { get; init; } = TimeSpan.FromSeconds(7);

    /// <summary>Minimum time between two stall reports against the same host.</summary>
    public TimeSpan SameHostStallCooldown { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// A host whose playback stalled or failed this recently is not chosen automatically while another host fast
    /// enough for the video exists. The benchmark reads the first megabyte of a file, which an edge node can serve
    /// at full speed while it delivers the rest below real time, so such a host keeps winning it.
    /// </summary>
    public TimeSpan StallQuarantine { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Past the quarantine, a host that failed playback more than once keeps ranking lower: every failure beyond
    /// the first halves its measured throughput in the ranking, and a failure counts half after this long.
    /// <see cref="TimeSpan.Zero"/> disables the penalty.
    /// </summary>
    public TimeSpan StallPenaltyHalfLife { get; init; } = TimeSpan.FromDays(3);

    /// <summary>User agent of probe requests; pass the one mpv uses. Null keeps the HttpClient default.</summary>
    public string? UserAgent { get; init; }

    /// <summary>Referer of probe requests; pass the one mpv uses.</summary>
    public string Referer { get; init; } = "https://www.bilibili.com/";

    /// <summary>Optional diagnostic sink. Never receives signed URLs.</summary>
    public Action<string>? Log { get; init; }
}
