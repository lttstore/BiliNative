namespace BiliNative.Network.Cdn;

/// <summary>
/// One player health sample. With libmpv: <see cref="Position"/> = <c>time-pos</c>,
/// <see cref="BufferedAhead"/> = <c>demuxer-cache-duration</c>, <see cref="Playing"/> = not <c>pause</c>,
/// <see cref="Seeking"/> = <c>seeking</c>.
/// </summary>
/// <param name="At">Monotonic sample time.</param>
public readonly record struct PlaybackHealthSample(TimeSpan At, double Position, double BufferedAhead, bool Playing, bool Seeking);

/// <summary>Thresholds of <see cref="CdnStallDetector"/>.</summary>
public sealed record CdnStallDetectorOptions
{
    /// <summary>Sample the player this often.</summary>
    public TimeSpan SampleInterval { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Report a stall when the player waits on an empty buffer (<c>paused-for-cache</c>) this long.</summary>
    public TimeSpan EmptyBufferConfirm { get; init; } = TimeSpan.FromSeconds(2.5);

    /// <summary>Same, right after start, seek or a host switch, while the first requests are in flight.</summary>
    public TimeSpan EmptyBufferConfirmAfterSeek { get; init; } = TimeSpan.FromSeconds(4.5);

    /// <summary>A draining buffer must still match after this extra delay before it is reported.</summary>
    public TimeSpan PreemptiveConfirm { get; init; } = TimeSpan.FromSeconds(1.5);

    /// <summary>Samples to keep: enough to cover <see cref="SlowDrainMaximumWindow"/>.</summary>
    public int MaximumSamples { get; init; } = 31;

    public double LowBufferSeconds { get; init; } = 8;

    public double MinimumBufferedSeconds { get; init; } = 0.5;

    public double MinimumDrainSeconds { get; init; } = 6;

    public TimeSpan MinimumWindow { get; init; } = TimeSpan.FromSeconds(8);

    public TimeSpan MaximumWindow { get; init; } = TimeSpan.FromSeconds(16);

    public double MinimumPlaybackAdvanceSeconds { get; init; } = 6;

    public double MaximumPlaybackRate { get; init; } = 3;

    public int MinimumSamples { get; init; } = 5;

    public int DecliningSampleCount { get; init; } = 5;

    public double MaximumReboundSeconds { get; init; } = 0.5;

    /// <summary>
    /// A host that delivers slightly less than real time drains the buffer too slowly for the fast rule above.
    /// Below this much buffer, a drain of <see cref="SlowDrainSeconds"/> over <see cref="SlowDrainWindow"/> counts.
    /// </summary>
    public double SlowDrainBufferSeconds { get; init; } = 20;

    public double SlowDrainSeconds { get; init; } = 6;

    public TimeSpan SlowDrainWindow { get; init; } = TimeSpan.FromSeconds(40);

    public TimeSpan SlowDrainMaximumWindow { get; init; } = TimeSpan.FromSeconds(60);

    public double SlowDrainPlaybackAdvanceSeconds { get; init; } = 24;

    /// <summary>
    /// This many separate waits on an empty buffer within <see cref="RebufferWindow"/> are a stall, even when each
    /// wait ends before <see cref="EmptyBufferConfirm"/>.
    /// </summary>
    public int RebufferCount { get; init; } = 3;

    public TimeSpan RebufferWindow { get; init; } = TimeSpan.FromSeconds(90);
}

/// <summary>
/// Detects a buffer that keeps draining while playing, so the next host can be tried before the picture freezes,
/// and playback that keeps running dry in short waits. Clear the samples on pause, seek and host switches.
/// </summary>
public static class CdnStallDetector
{
    /// <summary>
    /// True when the forward buffer is low (but not empty) and has been draining while playing: either at least
    /// 6 s within the last 8-16 s below 8 s of buffer, or at least 6 s within the last 40-60 s below 20 s of buffer.
    /// </summary>
    public static bool ShouldPreemptivelyRecover(IReadOnlyList<PlaybackHealthSample> samples, CdnStallDetectorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(samples);
        var policy = options ?? new CdnStallDetectorOptions();
        return IsDraining(samples, policy, policy.LowBufferSeconds, policy.MinimumWindow, policy.MaximumWindow,
                   policy.MinimumDrainSeconds, policy.MinimumPlaybackAdvanceSeconds) ||
               IsDraining(samples, policy, policy.SlowDrainBufferSeconds, policy.SlowDrainWindow, policy.SlowDrainMaximumWindow,
                   policy.SlowDrainSeconds, policy.SlowDrainPlaybackAdvanceSeconds);
    }

    /// <summary>
    /// True when playback waited on an empty buffer at least <see cref="CdnStallDetectorOptions.RebufferCount"/>
    /// times within <see cref="CdnStallDetectorOptions.RebufferWindow"/>. <paramref name="rebufferStarts"/> holds the
    /// monotonic times at which the waits began, excluding those caused by a seek or a load.
    /// </summary>
    public static bool IsRebufferingRepeatedly(IReadOnlyList<TimeSpan> rebufferStarts, TimeSpan now, CdnStallDetectorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(rebufferStarts);
        var policy = options ?? new CdnStallDetectorOptions();
        var recent = 0;
        foreach (var start in rebufferStarts)
        {
            if (start <= now && now - start <= policy.RebufferWindow)
            {
                recent++;
            }
        }

        return recent >= Math.Max(policy.RebufferCount, 1);
    }

    private static bool IsDraining(
        IReadOnlyList<PlaybackHealthSample> samples,
        CdnStallDetectorOptions policy,
        double lowBufferSeconds,
        TimeSpan minimumWindow,
        TimeSpan maximumWindow,
        double minimumDrainSeconds,
        double minimumAdvanceSeconds)
    {
        if (samples.Count < policy.MinimumSamples)
        {
            return false;
        }

        var current = samples[^1];
        if (!IsValid(current) ||
            current.BufferedAhead <= policy.MinimumBufferedSeconds ||
            current.BufferedAhead > lowBufferSeconds)
        {
            return false;
        }

        var recent = samples.Where(s => IsValid(s) && s.At <= current.At && current.At - s.At <= maximumWindow).ToList();
        if (recent.Count < policy.MinimumSamples)
        {
            return false;
        }

        var baselines = recent.Where(s => current.At - s.At >= minimumWindow).ToList();
        if (baselines.Count == 0)
        {
            return false;
        }

        var baseline = baselines.Aggregate((best, s) => s.BufferedAhead > best.BufferedAhead ? s : best);
        var window = recent.Where(s => s.At >= baseline.At).ToList();
        for (var i = 1; i < window.Count; i++)
        {
            if (window[i].Position + 0.5 < window[i - 1].Position)
            {
                return false;
            }
        }

        var declining = recent.Skip(Math.Max(recent.Count - policy.DecliningSampleCount, 0)).ToList();
        if (declining.Count < policy.DecliningSampleCount)
        {
            return false;
        }

        for (var i = 1; i < declining.Count; i++)
        {
            if (declining[i].BufferedAhead > declining[i - 1].BufferedAhead + policy.MaximumReboundSeconds)
            {
                return false;
            }
        }

        var elapsed = (current.At - baseline.At).TotalSeconds;
        var advance = current.Position - baseline.Position;
        var drain = baseline.BufferedAhead - current.BufferedAhead;
        return elapsed > 0 &&
               advance >= minimumAdvanceSeconds &&
               advance <= elapsed * policy.MaximumPlaybackRate + 2 &&
               drain >= minimumDrainSeconds;
    }

    private static bool IsValid(PlaybackHealthSample sample) =>
        double.IsFinite(sample.Position) && double.IsFinite(sample.BufferedAhead) && sample.Playing && !sample.Seeking;
}
