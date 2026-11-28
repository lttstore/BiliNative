namespace BiliNative.Network.Playback;

/// <summary>A throughput measured at the start of one playback.</summary>
public sealed record StartSample
{
    public double Mbps { get; init; }

    public DateTimeOffset At { get; init; }
}

/// <summary>Throughput measured at the start of recent playbacks on one network and CDN host, oldest first.</summary>
public sealed record ThroughputHistory
{
    public IReadOnlyList<StartSample> Starts { get; init; } = [];

    /// <summary>Rates of the format before <see cref="Starts"/>, all taken as measured at <see cref="UpdatedAt"/>; read, never written.</summary>
    public IReadOnlyList<double>? StartMbps { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>A stream this machine failed to decode smoothly; heavier streams of the same codec are avoided until <see cref="Until"/>.</summary>
public sealed record DeviceStrike
{
    public int CodecId { get; init; }

    /// <summary>Pixels per second of the stream that failed.</summary>
    public double PixelRate { get; init; }

    public int Strikes { get; init; }

    public DateTimeOffset Until { get; init; }
}

/// <summary>What the automatic quality mode remembers between playbacks, as pure functions over the stored records.</summary>
public static class AutoQualityMemory
{
    /// <summary>Starts kept per network and host.</summary>
    public const int StartSamples = 6;

    /// <summary>
    /// A start older than this says nothing about the network any more. Each start carries its own time, so one bad
    /// evening ages out by the next day however often the history is added to.
    /// </summary>
    public static readonly TimeSpan StartTtl = TimeSpan.FromHours(12);

    /// <summary>Days a failed stream is avoided: one per strike, up to a week.</summary>
    public const int MaximumAvoidDays = 7;

    /// <summary>A strike is forgotten this long after its avoidance ended.</summary>
    public static readonly TimeSpan StrikeTtl = TimeSpan.FromDays(30);

    /// <summary>
    /// Adds a start; rates that are not a measurement (not positive or not finite) are not kept. Rates of the earlier
    /// format are dropped then: they were the lower of two instantaneous download rates, which read 0 whenever one
    /// fell between two requests, so a single new measurement says more than all of them.
    /// </summary>
    public static ThroughputHistory AddStart(ThroughputHistory? history, double mbps, DateTimeOffset now)
    {
        var samples = (history?.Starts ?? []).Where(s => now - s.At < StartTtl).ToList();
        if (double.IsFinite(mbps) && mbps > 0)
        {
            samples.Add(new StartSample { Mbps = Math.Round(mbps, 2), At = now });
        }
        return new ThroughputHistory
        {
            Starts = samples.Skip(Math.Max(samples.Count - StartSamples, 0)).ToList(),
            UpdatedAt = now,
        };
    }

    /// <summary>
    /// The throughput a start can count on: the median of the recent starts. One slow start (a file no edge node
    /// had cached yet, a moment of congestion) or one fast one moves the median by a single place, so neither
    /// decides the next start on its own, yet a network that really became slow or fast takes over within a few
    /// starts. Null without a recent start.
    /// </summary>
    public static double? StartEstimate(ThroughputHistory? history, DateTimeOffset now)
    {
        var recent = Samples(history).Where(s => now - s.At < StartTtl && s.Mbps > 0).Select(s => s.Mbps).Order().ToList();
        if (recent.Count == 0)
        {
            return null;
        }
        var middle = recent.Count / 2;
        return recent.Count % 2 == 1 ? recent[middle] : (recent[middle - 1] + recent[middle]) / 2;
    }

    /// <summary>True when a stream of the same codec at most as heavy as <paramref name="candidate"/> failed recently.</summary>
    public static bool IsAvoided(IEnumerable<DeviceStrike> strikes, QualityCandidate candidate, DateTimeOffset now) =>
        strikes.Any(s => s.CodecId == candidate.CodecId && s.Until > now && s.PixelRate <= candidate.PixelRate * 1.05);

    /// <summary>Records that <paramref name="candidate"/> could not be decoded smoothly and drops forgotten strikes.</summary>
    public static List<DeviceStrike> AddStrike(IEnumerable<DeviceStrike> strikes, QualityCandidate candidate, DateTimeOffset now)
    {
        var kept = strikes.Where(s => now - s.Until < StrikeTtl).ToList();
        var index = kept.FindIndex(s => s.CodecId == candidate.CodecId && Math.Abs(s.PixelRate - candidate.PixelRate) <= candidate.PixelRate * 0.1);
        var count = (index >= 0 ? kept[index].Strikes : 0) + 1;
        var strike = new DeviceStrike
        {
            CodecId = candidate.CodecId,
            PixelRate = candidate.PixelRate,
            Strikes = count,
            Until = now + TimeSpan.FromDays(Math.Min(count, MaximumAvoidDays)),
        };
        if (index >= 0)
        {
            kept[index] = strike;
        }
        else
        {
            kept.Add(strike);
        }

        return kept;
    }

    /// <summary>
    /// The starts of a history in either format, oldest first; one of the earlier format is read until its first new
    /// start. A history read from a file of the earlier format has no <see cref="ThroughputHistory.Starts"/> at all:
    /// a source-generated deserializer sets a property the file lacks to null instead of keeping its initial value.
    /// </summary>
    private static IEnumerable<StartSample> Samples(ThroughputHistory? history) =>
        history is null ? []
        : history.Starts is { Count: > 0 } starts ? starts
        : (history.StartMbps ?? []).Where(m => double.IsFinite(m) && m > 0).Select(m => new StartSample { Mbps = m, At = history.UpdatedAt });
}
