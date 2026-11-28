namespace BiliNative.Network.Playback;

/// <summary>Figures read from mpv for one health sample.</summary>
/// <param name="FeedBytesPerSecond"><c>cache-speed</c>; negative when unknown.</param>
/// <param name="AvSyncSeconds"><c>avsync</c>: how far video and audio are apart.</param>
/// <param name="DroppedFrames">Frames dropped by the decoder or the output, or shown late, since the file was loaded.</param>
/// <param name="CacheIdle"><c>demuxer-cache-idle</c>: mpv stopped reading ahead because its cache is full or the file ended.</param>
public readonly record struct PlayerStats(double FeedBytesPerSecond, double AvSyncSeconds, long DroppedFrames, bool CacheIdle);

/// <summary>
/// Collects what the automatic quality mode observes while a stream plays and turns it into
/// <see cref="AutoQualityInputs"/>. Times are monotonic milliseconds supplied by the caller. Used on one thread,
/// except <see cref="OnHitch"/>.
/// </summary>
/// <remarks>
/// A download rate is a throughput sample only while mpv is reading as fast as the host delivers: not in the
/// first 1.5 s of a stream or 2 s after a seek (the figures still belong to the previous file or connection), not
/// while or right after the cache is idle (reading then follows playback, or stops and starts in bursts), and not a
/// zero rate while the buffer holds (a gap between two requests). A zero rate while the buffer drains is the host
/// failing and does count.
/// </remarks>
public sealed class AutoQualityMonitor
{
    private const double DesyncSeconds = 0.15;
    private const long BufferTrendMs = 4500;
    private const long DropWindowMs = 10_000;
    private const long HitchWindowMs = 20_000;
    private const long RebufferWindowMs = 60_000;
    private const long LoadSettleMs = 1500;
    private const long SeekSettleMs = 2000;

    /// <summary>
    /// Throughput samples averaged into the sustained estimate: a minute holds two periods of the slowest swings
    /// seen on Wi-Fi and mobile links (20-30 s), so the mean is not caught at a peak or in a trough.
    /// </summary>
    private const long CapacityWindowMs = 60_000;

    /// <summary>Latest samples averaged into the feed that step-down decisions use: 4 s, so one burst or gap does not decide.</summary>
    private const int FeedSamples = 2;

    /// <summary>A freeze of the picture only counts against the machine once start-up is over and with data buffered.</summary>
    private const long HitchGraceMs = 5000;
    private const double HitchMinimumBufferSeconds = 2;

    /// <summary>Pause after a probe, doubled after each one that did not allow a step up.</summary>
    private const long ProbePauseMs = 15_000;
    private const long MaximumProbePauseMs = 120_000;

    /// <summary>
    /// A step down this soon after stepping up to a tier means the step up failed: the feed measured before it did
    /// not hold for the heavier stream. The minute matches the throughput window, the time the new stream needs to
    /// show its own sustained feed.
    /// </summary>
    private const long TrialMs = 60_000;

    /// <summary>
    /// A tier left in a step down is not stepped up to again for <see cref="BlockMs"/>; one whose step up failed for
    /// <see cref="FailedBlockMs"/>, doubled with each further failure up to <see cref="MaximumFailedBlockMs"/>, so a
    /// link that sits between two tiers tries the upper one at most a handful of times an hour.
    /// </summary>
    private const long BlockMs = 60_000;
    private const long FailedBlockMs = 120_000;
    private const long MaximumFailedBlockMs = 1_800_000;

    private readonly Dictionary<int, (long Until, int Failures)> _blocked = [];
    private readonly Dictionary<int, long> _steppedUpAt = [];
    private readonly HashSet<int> _failed = [];
    private readonly List<(long At, double Mbps)> _throughput = [];
    private readonly List<(long At, double Buffer)> _buffers = [];
    private readonly List<(long At, long Drops)> _drops = [];
    private readonly List<long> _hitches = [];
    private readonly List<long> _rebuffers = [];
    private readonly List<double> _startSamples = [];

    private long _loadedAt;
    private long _seekAt;
    private long _firstFrameAt;
    private long _rebufferingSince;
    private double _buffer;
    private double _lastBuffer;
    private bool _bufferFull;
    private bool _wasIdle;
    private bool _cachedToEnd;
    private int _slowSamples;
    private int _desyncSamples;
    private bool _initialLoad;
    private bool _startRecorded;

    /// <summary>The last step up: the stream it left, the tier it went to and when.</summary>
    private (QualityCandidate? From, int Qn, long At)? _trial;

    /// <summary>The sustained estimate when the window last held samples, kept while none arrive (a full cache, a pause).</summary>
    private (double Mbps, double Variation, int Samples, long At)? _estimate;

    private QualityCandidate? _probeTarget;
    private double _probeMbps;
    private long _probeAt;
    private bool _probeRunning;
    private long _nextProbeAt;
    private int _probeFailures;

    /// <summary>Streams of the current video the automatic mode chooses from.</summary>
    public IReadOnlyList<QualityCandidate> Candidates { get; set; } = [];

    /// <summary>The stream chosen for the current video; null when the automatic mode is not in charge.</summary>
    public QualityCandidate? Current { get; set; }

    public int Switches { get; private set; }

    public bool LastSwitchDown { get; private set; }

    /// <summary>CDN node switching has nothing left to offer for this video, so quality is the only lever.</summary>
    public bool NodeLeverSpent { get; set; }

    /// <summary>A new video: forget everything.</summary>
    public void ResetPlayback()
    {
        Candidates = [];
        Current = null;
        Switches = 0;
        LastSwitchDown = false;
        NodeLeverSpent = false;
        _blocked.Clear();
        _steppedUpAt.Clear();
        _failed.Clear();
        _trial = null;
        _throughput.Clear();
        _estimate = null;
        _probeFailures = 0;
        _initialLoad = true;
        _startRecorded = false;
    }

    /// <summary>
    /// A stream starts loading. <paramref name="sameHost"/>: a quality switch on the node already playing, whose
    /// throughput still holds; a new video or another node starts measuring afresh.
    /// </summary>
    public void OnLoad(long now, bool sameHost = false)
    {
        _loadedAt = now;
        _firstFrameAt = 0;
        _rebufferingSince = 0;
        _buffer = _lastBuffer = 0;
        _bufferFull = _cachedToEnd = _wasIdle = false;
        _slowSamples = _desyncSamples = 0;
        _buffers.Clear();
        _drops.Clear();
        _rebuffers.Clear();
        _startSamples.Clear();
        if (!sameHost)
        {
            _throughput.Clear();
            _estimate = null;
        }
        lock (_hitches)
        {
            _hitches.Clear();
        }
        _probeTarget = null;
        _probeRunning = false;
        _nextProbeAt = 0;
    }

    public void OnFirstFrame(long now)
    {
        if (_firstFrameAt == 0)
        {
            _firstFrameAt = now;
        }
    }

    /// <summary>A seek began or ended: the cache may be dropped and refilled over a new connection.</summary>
    public void OnSeek(long now)
    {
        _seekAt = now;
        _buffers.Clear();
        _slowSamples = 0;
    }

    /// <summary>A wait on an empty buffer that no seek or load explains began or ended.</summary>
    public void OnRebuffer(long now, bool began)
    {
        _rebufferingSince = began ? now : 0;
        if (began)
        {
            _rebuffers.Add(now);
        }
    }

    /// <summary>The picture froze although playback was steady. Called on the mpv event thread.</summary>
    public void OnHitch(long now, double bufferedSeconds)
    {
        if (bufferedSeconds >= HitchMinimumBufferSeconds)
        {
            lock (_hitches)
            {
                _hitches.Add(now);
            }
        }
    }

    /// <summary>
    /// The automatic mode moved to <paramref name="target"/>. The tier left in a step down is kept away from for
    /// a while, longer each time when the step down undid a step up that had just been made.
    /// </summary>
    public void OnSwitch(QualityCandidate target, bool down, bool device, long now)
    {
        if (down && !device && Current is { } left)
        {
            var trial = _steppedUpAt.TryGetValue(left.Qn, out var upAt) && now - upAt <= TrialMs;
            if (trial)
            {
                var failures = _blocked.GetValueOrDefault(left.Qn).Failures + 1;
                _blocked[left.Qn] = (now + Math.Min(FailedBlockMs << Math.Min(failures - 1, 16), MaximumFailedBlockMs), failures);
                _failed.Add(left.Qn);
            }
            else
            {
                _blocked[left.Qn] = (now + BlockMs, _blocked.GetValueOrDefault(left.Qn).Failures);
            }
        }
        _trial = down ? null : (Current, target.Qn, now);
        if (!down)
        {
            _steppedUpAt[target.Qn] = now;
        }
        Current = target;
        Switches++;
        LastSwitchDown = down;
        _initialLoad = false;
        _probeFailures = 0;
    }

    /// <summary>
    /// The move to <paramref name="target"/> did not come about and playback stays on <paramref name="back"/>;
    /// the tier is not stepped up to again for a while, doubled each time.
    /// </summary>
    public void OnSwitchFailed(QualityCandidate target, QualityCandidate back, long now)
    {
        var failures = _blocked.GetValueOrDefault(target.Qn).Failures + 1;
        _blocked[target.Qn] = (now + Math.Min(BlockMs << Math.Min(failures - 1, 16), MaximumFailedBlockMs), failures);
        _steppedUpAt.Remove(target.Qn);
        _trial = null;
        Current = back;
        Switches = Math.Max(0, Switches - 1);
    }

    public void AddSample(long now, PlayerStats stats, double bufferSeconds, bool cachedToEnd, double speed, bool dropsIntended)
    {
        var settled = now - _loadedAt >= LoadSettleMs && now - _seekAt >= SeekSettleMs;
        var idle = cachedToEnd || stats.CacheIdle;
        var draining = bufferSeconds < _lastBuffer - 0.2;
        double? feed = settled && stats.FeedBytesPerSecond >= 0 ? stats.FeedBytesPerSecond * 8 / 1_000_000 : null;
        var valid = feed is { } rate && !idle && !_wasIdle && (rate > 0 || draining);

        _buffer = bufferSeconds;
        _lastBuffer = bufferSeconds;
        _cachedToEnd = cachedToEnd;
        _bufferFull = idle;
        _wasIdle = idle;
        if (valid)
        {
            _throughput.Add((now, feed!.Value));
            if (_initialLoad && !_startRecorded)
            {
                _startSamples.Add(feed.Value);
            }
            _slowSamples = Current is { } current && feed.Value < current.Mbps * Math.Max(speed, 0.25) ? _slowSamples + 1 : 0;
        }
        else if (idle)
        {
            _slowSamples = 0;
        }
        _throughput.RemoveAll(t => now - t.At > CapacityWindowMs);
        if (_throughput.Count > 0)
        {
            var mean = _throughput.Average(t => t.Mbps);
            var deviation = Math.Sqrt(_throughput.Average(t => (t.Mbps - mean) * (t.Mbps - mean)));
            _estimate = (mean, mean > 0 ? deviation / mean : 0, _throughput.Count, _throughput[^1].At);
        }

        _buffers.Add((now, bufferSeconds));
        _buffers.RemoveAll(b => now - b.At > BufferTrendMs);

        if (dropsIntended || now - _loadedAt < LoadSettleMs)
        {
            _drops.Clear();
            _desyncSamples = 0;
        }
        else
        {
            _drops.Add((now, stats.DroppedFrames));
            _drops.RemoveAll(d => now - d.At > DropWindowMs);
            _desyncSamples = Math.Abs(stats.AvSyncSeconds) >= DesyncSeconds ? _desyncSamples + 1 : 0;
        }
    }

    /// <summary>
    /// The throughput of the start of this playback, once: the mean of the first two throughput samples, or what
    /// filling the cache took when it was full before that. Null when not available (yet).
    /// </summary>
    public double? TakeStartSample(long now)
    {
        if (!_initialLoad || _startRecorded || _firstFrameAt == 0 || Current is not { } current)
        {
            return null;
        }
        double? sample = _startSamples.Count >= 2
            ? (_startSamples[0] + _startSamples[1]) / 2
            : _bufferFull && now > _loadedAt ? current.Mbps * _buffer / ((now - _loadedAt) / 1000.0) : null;
        _startRecorded = sample is > 0;
        return _startRecorded ? sample : null;
    }

    public bool TryBeginProbe(long now)
    {
        if (_probeRunning || now < _nextProbeAt)
        {
            return false;
        }
        _probeRunning = true;
        _probeTarget = null;
        _nextProbeAt = long.MaxValue;
        return true;
    }

    /// <summary>
    /// <paramref name="mbps"/> is null when the probe failed; a probe that read nothing counts as failed. A step
    /// up that follows resets the pause.
    /// </summary>
    public void OnProbeResult(QualityCandidate target, double? mbps, long now)
    {
        _probeRunning = false;
        _nextProbeAt = now + Math.Min(ProbePauseMs << Math.Min(_probeFailures, 4), MaximumProbePauseMs);
        _probeFailures++;
        if (mbps is > 0 and var rate)
        {
            _probeTarget = target;
            _probeMbps = rate;
            _probeAt = now;
        }
    }

    public AutoQualityInputs? BuildInputs(long now, int preference, double speed, bool playing, bool seeking, long lastSeekAt, double remainingSeconds, bool nodeSwitchAvailable)
    {
        if (Current is not { } current || Candidates.Count == 0)
        {
            return null;
        }
        _rebuffers.RemoveAll(t => now - t > RebufferWindowMs);
        int hitches;
        lock (_hitches)
        {
            _hitches.RemoveAll(t => now - t > HitchWindowMs);
            hitches = _firstFrameAt == 0 ? 0 : _hitches.Count(t => t - _firstFrameAt >= HitchGraceMs);
        }
        var recent = _throughput.Where(t => t.At >= _loadedAt).TakeLast(FeedSamples).ToList();

        return new AutoQualityInputs
        {
            Candidates = Candidates,
            Current = current,
            Preference = preference,
            Speed = speed,
            Playing = playing,
            Seeking = seeking,
            SinceFirstFrameSeconds = _firstFrameAt == 0 ? -1 : (now - _firstFrameAt) / 1000.0,
            SinceSeekSeconds = lastSeekAt == 0 ? double.MaxValue : (now - lastSeekAt) / 1000.0,
            Switches = Switches,
            LastSwitchDown = LastSwitchDown,
            BufferSeconds = _buffer,
            BufferDeltaSeconds = _buffers.Count >= 2 ? _buffers[^1].Buffer - _buffers[0].Buffer : 0,
            BufferFull = _bufferFull,
            CachedToEnd = _cachedToEnd,
            RemainingSeconds = remainingSeconds,
            FeedMbps = recent.Count > 0 ? recent.Average(t => t.Mbps) : null,
            SlowFeedSamples = _slowSamples,
            CapacityMbps = _estimate?.Mbps,
            CapacityVariation = _estimate?.Variation ?? 0,
            CapacitySamples = _estimate?.Samples ?? 0,
            CapacityAgeSeconds = _estimate is { } e ? (now - e.At) / 1000.0 : double.MaxValue,
            RebufferingSeconds = _rebufferingSince == 0 ? 0 : (now - _rebufferingSince) / 1000.0,
            RecentRebuffers = _rebuffers.Count,
            DroppedFrames = _drops.Count >= 2 ? (int)Math.Max(0, _drops[^1].Drops - _drops[0].Drops) : 0,
            DesyncSamples = _desyncSamples,
            LocalHitches = hitches,
            Probe = _probeTarget is { } probed ? new QualityProbe(probed.Qn, _probeMbps, (now - _probeAt) / 1000.0) : null,
            ProbeAllowed = !_probeRunning && now >= _nextProbeAt,
            BlockedQns = _blocked.Where(b => b.Value.Until > now).Select(b => b.Key).ToHashSet(),
            FailedQns = _failed,
            TrialFrom = _trial is { From: { } from } trial && trial.Qn == current.Qn && now - trial.At <= TrialMs ? from : null,
            NodeSwitchAvailable = nodeSwitchAvailable && !NodeLeverSpent,
        };
    }
}
