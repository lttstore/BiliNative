using static System.FormattableString;

namespace BiliNative.Network.Playback;

/// <summary>Thresholds of <see cref="AutoQuality"/>. Rates are Mbit/s, times are seconds.</summary>
public sealed record AutoQualityOptions
{
    /// <summary>Start-up: a stream may use this share of the throughput measured at earlier starts.</summary>
    public double StartMargin { get; init; } = 0.7;

    /// <summary>
    /// Start-up without a measurement: the throughput to assume. A file no edge node has cached yet arrives at
    /// about 8 Mbit/s for its first seconds; this stays below that, which with the margin allows a usual 1080P.
    /// </summary>
    public double AssumedStartMbps { get; init; } = 6;

    /// <summary>Start-up without a measurement: share of the CDN benchmark figure a stream may use, when that is less.</summary>
    public double PriorMargin { get; init; } = 0.5;

    /// <summary>No decision this soon after a seek started.</summary>
    public double SeekGrace { get; init; } = 3;

    /// <summary>A feed below this share of the stream's bitrate cannot keep it playing.</summary>
    public double SlowFeedRatio { get; init; } = 0.95;

    /// <summary>A wait on an empty buffer or repeated waits are blamed on the bitrate unless the feed exceeds it by this factor.</summary>
    public double HealthyFeedRatio { get; init; } = 1.2;

    /// <summary>A wait on an empty buffer this long steps down.</summary>
    public double RebufferConfirm { get; init; } = 1;

    /// <summary>This many waits on an empty buffer within the window the caller counts (60 s) step down.</summary>
    public int RebufferLimit { get; init; } = 2;

    /// <summary>A slow feed steps down once the buffer is below this …</summary>
    public double LowBuffer { get; init; } = 10;

    /// <summary>… and would run dry within this long at the measured feed.</summary>
    public double DrainHorizon { get; init; } = 10;

    /// <summary>Slow samples in a row needed for that, unless the buffer is below <see cref="UrgentBuffer"/>.</summary>
    public int SlowSamples { get; init; } = 2;

    public double UrgentBuffer { get; init; } = 3;

    /// <summary>
    /// Stepping down, the new stream may use this share of the measured feed. The reload has to fetch the picture
    /// from the last keyframe again, so the lighter the stream against the feed, the shorter the interruption.
    /// </summary>
    public double DownMargin { get; init; } = 0.7;

    /// <summary>
    /// While another CDN node can still be tried, quality only steps down to streams of at least this picture
    /// (720P): a feed too slow even for that is the node's fault, and the node is switched first.
    /// </summary>
    public long NodeFirstBelowPixels { get; init; } = 900_000;

    /// <summary>
    /// Stepping up, the sustained throughput (the mean over the last minute) must be at least this many times the
    /// new stream's bitrate. A step up gives up what was buffered and starts the new stream with about 2 s, so the
    /// feed has to refill it: at 1.2x a steady link gains 12 s of buffer per minute. Against the step-down
    /// threshold of <see cref="SlowFeedRatio"/> this leaves a gap of 1.26x, wider than the swing of the minute mean
    /// on a steady link, so the two rules do not take turns. Hosts in the logs that cap one connection at about
    /// 5.7 Mbit/s still carry 1080P60 (4.6 Mbit/s) at this ratio.
    /// </summary>
    public double UpHeadroom { get; init; } = 1.2;

    /// <summary>
    /// Headroom added per unit of variation (standard deviation over mean) of the samples in that minute: a link that
    /// swings by half its mean (Wi-Fi with interference, a periodic outage) needs 1.4x, so a trough right after
    /// the switch finds enough buffer.
    /// </summary>
    public double UpHeadroomPerVariation { get; init; } = 0.4;

    public double MaximumUpHeadroom { get; init; } = 2;

    /// <summary>With fewer throughput samples than <see cref="SteadySamples"/> (10 s) the variation is unknown and this headroom applies.</summary>
    public double FewSamplesHeadroom { get; init; } = 1.6;

    public int SteadySamples { get; init; } = 5;

    /// <summary>
    /// A throughput estimate whose last sample is older than this is stale: the cache has been full or playback
    /// paused, so nothing was read at the host's pace. With the cache full it then only bounds a step of one tier,
    /// confirmed by a probe; with the cache reading again, the next samples are waited for.
    /// </summary>
    public double CapacityFresh { get; init; } = 30;

    /// <summary>A stale estimate older than this no longer bounds anything: the network may have changed since.</summary>
    public double CapacityExpired { get; init; } = 300;

    /// <summary>
    /// A probe is a burst of a few megabytes on a fresh connection, timed from its first byte: in the logs it read
    /// 1-20x what the playing stream was fed. It is taken at this share, and only confirms that the node delivers
    /// the target file; the sustained throughput decides how far to step.
    /// </summary>
    public double ProbeDiscount { get; init; } = 0.6;

    /// <summary>Time on the current stream before stepping up: the first step of a playback, later ones, and after a step down.</summary>
    public double FirstDwell { get; init; } = 4;

    public double Dwell { get; init; } = 20;

    public double DwellAfterDown { get; init; } = 30;

    /// <summary>Buffer needed before stepping up: the first step of a playback, and later ones.</summary>
    public double FirstUpBuffer { get; init; } = 4;

    public double UpBuffer { get; init; } = 15;

    /// <summary>No step up this soon after a seek, or this close to the end.</summary>
    public double UpSeekGrace { get; init; } = 8;

    public double MinimumRemaining { get; init; } = 60;

    /// <summary>A probe of the target stream confirms a step up for this long.</summary>
    public double ProbeFresh { get; init; } = 20;

    /// <summary>The decoder is not judged this soon after the first frame.</summary>
    public double DeviceGrace { get; init; } = 8;

    /// <summary>Frames dropped or delayed within the window the caller counts (10 s) that mean the machine cannot keep up.</summary>
    public int DroppedFrameLimit { get; init; } = 15;

    /// <summary>Samples in a row with audio and video apart that mean the same.</summary>
    public int DesyncSampleLimit { get; init; } = 3;

    /// <summary>Freezes of the picture with data in the buffer, within the window the caller counts (20 s), that mean the same.</summary>
    public int HitchLimit { get; init; } = 3;

    /// <summary>The machine failing a stream moves to one with at most this share of its pixels per second.</summary>
    public double DevicePixelRateRatio { get; init; } = 0.6;
}

/// <summary>A range of a stream read from the playing host to measure what it delivers.</summary>
/// <param name="Qn">Tier of the stream that was read.</param>
/// <param name="Mbps">Measured rate.</param>
/// <param name="AgeSeconds">Time since the measurement.</param>
public sealed record QualityProbe(int Qn, double Mbps, double AgeSeconds);

/// <summary>What the player observed, sampled every couple of seconds while a stream plays.</summary>
public sealed record AutoQualityInputs
{
    /// <summary>Streams to choose from (see <see cref="QualityLadder.Candidates"/>).</summary>
    public required IReadOnlyList<QualityCandidate> Candidates { get; init; }

    /// <summary>The stream being played.</summary>
    public required QualityCandidate Current { get; init; }

    /// <summary>Frame rate / resolution preference, 0 … 4.</summary>
    public int Preference { get; init; } = QualityLadder.DefaultPreference;

    public double Speed { get; init; } = 1;

    public bool Playing { get; init; } = true;

    public bool Seeking { get; init; }

    /// <summary>Time since the first frame of the current stream; negative before it.</summary>
    public double SinceFirstFrameSeconds { get; init; }

    public double SinceSeekSeconds { get; init; } = double.MaxValue;

    /// <summary>Automatic switches so far in this playback, and whether the last one went down.</summary>
    public int Switches { get; init; }

    public bool LastSwitchDown { get; init; }

    /// <summary>Seconds of media buffered ahead, and its change over the last two samples.</summary>
    public double BufferSeconds { get; init; }

    public double BufferDeltaSeconds { get; init; }

    /// <summary>The player stopped reading ahead (its cache is full): the feed then says nothing about what the host can deliver.</summary>
    public bool BufferFull { get; init; }

    public bool CachedToEnd { get; init; }

    public double RemainingSeconds { get; init; } = double.MaxValue;

    /// <summary>Mean of the latest two throughput samples of the stream; null when none was taken since it was loaded.</summary>
    public double? FeedMbps { get; init; }

    /// <summary>Throughput samples in a row whose feed was below the stream's bitrate.</summary>
    public int SlowFeedSamples { get; init; }

    /// <summary>
    /// Sustained throughput: the mean of the throughput samples of the last minute on this node, or of the last
    /// minute that had any. Null before the first sample.
    /// </summary>
    public double? CapacityMbps { get; init; }

    /// <summary>Standard deviation over mean of those samples.</summary>
    public double CapacityVariation { get; init; }

    public int CapacitySamples { get; init; }

    /// <summary>Time since the latest of those samples.</summary>
    public double CapacityAgeSeconds { get; init; } = double.MaxValue;

    /// <summary>Length of the wait on an empty buffer in progress (0 when none), and waits within the last 60 s. Seeks excluded.</summary>
    public double RebufferingSeconds { get; init; }

    public int RecentRebuffers { get; init; }

    /// <summary>Frames dropped or delayed in the last 10 s, not counting drops the player asked for.</summary>
    public int DroppedFrames { get; init; }

    /// <summary>Samples in a row with audio and video more than 150 ms apart.</summary>
    public int DesyncSamples { get; init; }

    /// <summary>Freezes of the picture in the last 20 s while data was buffered.</summary>
    public int LocalHitches { get; init; }

    /// <summary>Latest probe, if any.</summary>
    public QualityProbe? Probe { get; init; }

    /// <summary>False while a probe runs or the pause after the previous one lasts.</summary>
    public bool ProbeAllowed { get; init; } = true;

    /// <summary>Tiers not to step up to for now: they were just left in a step down.</summary>
    public IReadOnlySet<int> BlockedQns { get; init; } = new HashSet<int>();

    /// <summary>Tiers a step up to failed in this playback: only a fresh sustained throughput, not a probe alone, leads back to them.</summary>
    public IReadOnlySet<int> FailedQns { get; init; } = new HashSet<int>();

    /// <summary>The stream the current one was stepped up from, while the step up is on trial (its first minute).</summary>
    public QualityCandidate? TrialFrom { get; init; }

    /// <summary>CDN node switching is on and still has a node to offer for this video.</summary>
    public bool NodeSwitchAvailable { get; init; }
}

public enum AutoQualityAction
{
    None,

    /// <summary>Reload with <see cref="AutoQualityDecision.Target"/> at the current position.</summary>
    Switch,

    /// <summary>Measure what the playing host delivers of <see cref="AutoQualityDecision.Target"/>, then decide again.</summary>
    Probe,
}

/// <param name="Reason">The inputs behind the decision, for the log.</param>
/// <param name="Device">The machine, not the network, could not sustain the current stream.</param>
public sealed record AutoQualityDecision(AutoQualityAction Action, QualityCandidate? Target, string Reason, bool Device = false)
{
    public static AutoQualityDecision None { get; } = new(AutoQualityAction.None, null, string.Empty);
}

/// <summary>
/// The automatic quality rules as pure functions of what was observed. Smoothness comes first: a stream is only
/// chosen when the network feeds it with a margin and the machine decodes it; among those the preference decides.
/// </summary>
public static class AutoQuality
{
    private static readonly AutoQualityOptions Defaults = new();

    /// <summary>
    /// Stream to start with: the best one whose bitrate fits the start throughput with a margin.
    /// <paramref name="startMbps"/> is the throughput measured at the start of earlier playbacks on this network;
    /// without it a modest figure is assumed, which the CDN benchmark figure <paramref name="priorMbps"/> can only
    /// lower further.
    /// </summary>
    public static (QualityCandidate? Pick, string Reason) ChooseInitial(
        IReadOnlyList<QualityCandidate> candidates, int preference, double? startMbps, double? priorMbps, AutoQualityOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var o = options ?? Defaults;
        if (candidates.Count == 0)
        {
            return (null, "no stream");
        }

        double budget;
        string reason;
        if (startMbps is { } measured)
        {
            budget = measured * o.StartMargin;
            reason = Invariant($"start throughput {measured:0.0} Mbps x {o.StartMargin:0.##}");
        }
        else
        {
            budget = o.AssumedStartMbps * o.StartMargin;
            reason = Invariant($"no throughput history, assuming {o.AssumedStartMbps:0.#} Mbps x {o.StartMargin:0.##}");
            if (priorMbps is { } prior && prior * o.PriorMargin < budget)
            {
                budget = prior * o.PriorMargin;
                reason = Invariant($"no throughput history, benchmark {prior:0.0} Mbps x {o.PriorMargin:0.##}");
            }
        }

        var pick = QualityLadder.Best(candidates.Where(c => c.Mbps <= budget), preference);
        return pick is not null ? (pick, reason) : (candidates.MinBy(c => c.Mbps), reason + ", nothing fits");
    }

    /// <summary>
    /// Decides whether to leave the current stream.
    /// Down, promptly: the machine drops frames; a wait on an empty buffer; a buffer about to run dry at a feed
    /// below the bitrate. The new stream must fit the measured feed; when none does the decision is left to CDN
    /// node switching. Up, slowly: after a dwell, with a healthy buffer and no recent trouble, to the best stream
    /// the sustained throughput carries with headroom (one tier at a time while a full cache hides the throughput),
    /// once a probe of it on the playing host confirms the node delivers it.
    /// </summary>
    public static AutoQualityDecision Decide(AutoQualityInputs s, AutoQualityOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(s);
        var o = options ?? Defaults;
        if (!s.Playing || s.Seeking || s.SinceSeekSeconds < o.SeekGrace || s.SinceFirstFrameSeconds < 0)
        {
            return AutoQualityDecision.None;
        }

        var current = s.Current;
        var speed = Math.Max(s.Speed, 0.25);
        double Need(QualityCandidate c) => c.Mbps * speed;
        var need = Need(current);

        // The machine cannot decode the stream: move to a lighter one.
        if (s.SinceFirstFrameSeconds >= o.DeviceGrace && DeviceTrouble(s, o) is { } deviceTrouble)
        {
            var lighter = QualityLadder.Best(s.Candidates.Where(c => c.PixelRate <= current.PixelRate * o.DevicePixelRateRatio), s.Preference);
            if (lighter is not null)
            {
                return new AutoQualityDecision(AutoQualityAction.Switch, lighter, deviceTrouble, Device: true);
            }
        }

        // With a full cache the player reads only what it plays, so the feed says nothing about the host.
        var feed = s.BufferFull ? null : s.FeedMbps;
        var slow = feed < need * o.SlowFeedRatio;
        var feedHealthy = feed >= need * o.HealthyFeedRatio;
        string? trouble = null;
        if (s.RebufferingSeconds >= o.RebufferConfirm && !feedHealthy)
        {
            trouble = Invariant($"rebuffering {s.RebufferingSeconds:0.0}s");
        }
        else if (s.RecentRebuffers >= o.RebufferLimit && !feedHealthy)
        {
            trouble = Invariant($"{s.RecentRebuffers} rebuffers in 60s");
        }
        else if (slow && s.BufferSeconds < o.LowBuffer && s.BufferDeltaSeconds <= 0 &&
                 s.BufferSeconds / (1 - feed!.Value / need) < o.DrainHorizon &&
                 (s.SlowFeedSamples >= o.SlowSamples || s.BufferSeconds < o.UrgentBuffer))
        {
            trouble = Invariant($"buffer {s.BufferSeconds:0.0}s draining");
        }

        if (trouble is not null)
        {
            var target = FallbackTarget(s, feed, o);
            var feedText = feed is { } f ? Invariant($"feed {f:0.0} Mbps < {need:0.0} Mbps, ") : string.Empty;
            return target is null
                ? AutoQualityDecision.None
                : new AutoQualityDecision(AutoQualityAction.Switch, target, feedText + trouble);
        }

        // Stepping up.
        var first = s.Switches == 0;
        var dwell = first ? o.FirstDwell : s.LastSwitchDown ? o.DwellAfterDown : o.Dwell;
        if (slow || s.RecentRebuffers > 0 || s.RebufferingSeconds > 0 || s.DroppedFrames > 0 || s.DesyncSamples > 0 || s.LocalHitches > 0 ||
            s.SinceFirstFrameSeconds < dwell || s.SinceSeekSeconds < o.UpSeekGrace ||
            s.BufferSeconds < (first ? o.FirstUpBuffer : o.UpBuffer) || s.RemainingSeconds < o.MinimumRemaining)
        {
            return AutoQualityDecision.None;
        }

        var currentScore = QualityLadder.Score(current, s.Preference);
        var better = s.Candidates
            .Where(c => QualityLadder.Score(c, s.Preference) > currentScore + 1e-6 && !s.BlockedQns.Contains(c.Qn))
            .OrderByDescending(c => QualityLadder.Score(c, s.Preference))
            .ToList();
        if (better.Count == 0)
        {
            return AutoQualityDecision.None;
        }

        // How far the throughput allows. A fresh estimate: any tier it carries with headroom for its swings, while
        // the latest feed carries it too (not in a trough right now). With a full cache nothing is measured, so one
        // tier at a time, within what was measured last unless that is long past, and never back to a tier whose
        // step up failed: that takes fresh throughput. Otherwise wait for samples.
        List<QualityCandidate> allowed;
        string basis;
        if (s.CapacityMbps is { } rate && s.CapacityAgeSeconds <= o.CapacityFresh)
        {
            var headroom = s.CapacitySamples >= o.SteadySamples
                ? Math.Clamp(o.UpHeadroom + o.UpHeadroomPerVariation * s.CapacityVariation, o.UpHeadroom, o.MaximumUpHeadroom)
                : o.FewSamplesHeadroom;
            allowed = better.Where(c => Need(c) * headroom <= rate && (feed is not { } latest || latest >= Need(c))).ToList();
            basis = Invariant($"throughput {rate:0.0} Mbps over {s.CapacitySamples} samples >= {headroom:0.00} x bitrate");
        }
        else if (s.BufferFull)
        {
            var bound = s.CapacityMbps is { } last && s.CapacityAgeSeconds <= o.CapacityExpired ? last : (double?)null;
            var next = better.MinBy(c => QualityLadder.Score(c, s.Preference))!;
            allowed = !s.FailedQns.Contains(next.Qn) && (bound is not { } b || Need(next) * o.UpHeadroom <= b) ? [next] : [];
            basis = Invariant($"buffer full at {s.BufferSeconds:0.0}s, one tier");
        }
        else
        {
            return AutoQualityDecision.None;
        }

        if (s.Probe is { } probe && probe.AgeSeconds <= o.ProbeFresh && s.Candidates.FirstOrDefault(c => c.Qn == probe.Qn) is { } probed)
        {
            // A probe of a stream also vouches for the lighter ones.
            var confirmed = allowed.FirstOrDefault(c => c.Mbps <= probed.Mbps + 1e-6 && Need(c) * o.UpHeadroom <= probe.Mbps * o.ProbeDiscount);
            if (confirmed is not null)
            {
                return new AutoQualityDecision(AutoQualityAction.Switch, confirmed, Invariant(
                    $"{basis}, probe {probe.Mbps:0.0} Mbps, buffer {s.BufferSeconds:0.0}s"));
            }
        }

        if (!s.ProbeAllowed || allowed.Count == 0)
        {
            return AutoQualityDecision.None;
        }
        return new AutoQualityDecision(AutoQualityAction.Probe, allowed[0], Invariant($"{basis}, buffer {s.BufferSeconds:0.0}s"));
    }

    /// <summary>
    /// The lighter stream to answer a stall with that the CDN layer is about to answer with another node, or null
    /// to leave it to the node. Quality is the remedy only when the bitrate is to blame: the recent feed falls
    /// short of the stream. A feed that carries the stream, or none at all, points at the node (a stall of its
    /// own, a dropped connection), and stepping down would only keep the stream low on a bad node.
    /// </summary>
    public static QualityCandidate? StallStepDown(AutoQualityInputs s, AutoQualityOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(s);
        var o = options ?? Defaults;
        var speed = Math.Max(s.Speed, 0.25);
        return s.FeedMbps is { } feed && !s.BufferFull && feed < s.Current.Mbps * speed * o.SlowFeedRatio ? FallbackTarget(s, feed, o) : null;
    }

    /// <summary>
    /// <see cref="StepDownTarget"/>, except that a step up failing within its trial goes back to where it came
    /// from while the feed still carries that: the margin of a fresh step down would undershoot the stream that
    /// just played well, and a third switch would follow to climb back to it.
    /// </summary>
    private static QualityCandidate? FallbackTarget(AutoQualityInputs s, double? feed, AutoQualityOptions o)
    {
        var speed = Math.Max(s.Speed, 0.25);
        return s.TrialFrom is { } back && back.Mbps < s.Current.Mbps && s.Candidates.Contains(back) &&
               (feed is not { } carried || carried >= back.Mbps * speed * o.SlowFeedRatio)
            ? back
            : StepDownTarget(s.Candidates, s.Current, feed, speed, s.Preference, s.NodeSwitchAvailable, o);
    }

    /// <summary>
    /// The stream to fall back to when the feed cannot keep <paramref name="current"/> playing: the best lighter
    /// one that fits <paramref name="feedMbps"/> with a margin, or the next lighter one when the feed is unknown.
    /// Null when nothing fits, or when only streams below 720P fit while another CDN node can still be tried: the
    /// node is then the lever to pull.
    /// </summary>
    public static QualityCandidate? StepDownTarget(
        IReadOnlyList<QualityCandidate> candidates, QualityCandidate current, double? feedMbps, double speed, int preference,
        bool nodeSwitchAvailable, AutoQualityOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(current);
        var o = options ?? Defaults;
        var lower = candidates.Where(c => c.Mbps < current.Mbps * 0.9 && (!nodeSwitchAvailable || c.Pixels >= o.NodeFirstBelowPixels));
        return feedMbps is { } feed
            ? QualityLadder.Best(lower.Where(c => c.Mbps * Math.Max(speed, 0.25) <= feed * o.DownMargin), preference)
            : lower.MaxBy(c => c.Mbps);
    }

    private static string? DeviceTrouble(AutoQualityInputs s, AutoQualityOptions o)
    {
        if (s.DroppedFrames >= o.DroppedFrameLimit)
        {
            return Invariant($"{s.DroppedFrames} frames dropped in 10s");
        }

        if (s.DesyncSamples >= o.DesyncSampleLimit)
        {
            return "video behind audio";
        }

        return s.LocalHitches >= o.HitchLimit ? Invariant($"{s.LocalHitches} frame hitches in 20s with data buffered") : null;
    }
}
