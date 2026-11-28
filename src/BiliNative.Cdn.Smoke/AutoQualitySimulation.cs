using System.Globalization;
using BiliNative.Network.Cdn;
using BiliNative.Network.Models;
using BiliNative.Network.Playback;

namespace BiliNative.Cdn.Smoke;

/// <summary>
/// Deterministic simulation of the automatic quality mode: a modelled mpv cache and network feed the real
/// <see cref="AutoQualityMonitor"/>, <see cref="AutoQuality"/> and <see cref="CdnStallDetector"/> through the same
/// steps <c>PlaybackController</c> takes, on a simulated clock, and the resulting switches are checked per scenario.
/// </summary>
internal static class AutoQualitySimulation
{
    /// <summary>Streams of the simulated video, bitrates as Bilibili serves them (video plus 132 kbit/s audio).</summary>
    internal static readonly QualityCandidate P360 = C(VideoQuality.P360, 0.4, 360, 30);
    internal static readonly QualityCandidate P480 = C(VideoQuality.P480, 0.7, 480, 30);
    internal static readonly QualityCandidate P720 = C(VideoQuality.P720, 1.0, 720, 30);
    internal static readonly QualityCandidate P1080 = C(VideoQuality.P1080, 1.7, 1080, 30);
    internal static readonly QualityCandidate P1080Plus = C(VideoQuality.P1080Plus, 2.5, 1080, 30);
    internal static readonly QualityCandidate P1080F60 = C(VideoQuality.P1080F60, 4.6, 1080, 60);
    internal static readonly QualityCandidate K4 = C(VideoQuality.K4, 7.7, 2160, 30);
    internal static readonly IReadOnlyList<QualityCandidate> Ladder = [P360, P480, P720, P1080, P1080Plus, P1080F60, K4];

    /// <summary>Leaning to resolution: the ladder above is then ordered by bitrate, so neighbours are neighbours.</summary>
    internal const int Preference = 3;

    private static int _failures;

    public static int Run()
    {
        _failures = 0;
        foreach (var scenario in Scenarios())
        {
            var result = new SimPlayer(scenario).Run();
            Report(scenario, result);
        }
        return _failures;
    }

    private static QualityCandidate C(int qn, double mbps, int height, int fps) =>
        new() { Qn = qn, CodecId = VideoCodec.Avc, Pixels = (long)height * height * 16 / 9, Fps = fps, Mbps = mbps };

    internal static int Rank(QualityCandidate c) => Ladder.ToList().FindIndex(l => l.Qn == c.Qn);

    internal static string Label(QualityCandidate c) => c.Qn switch
    {
        VideoQuality.P360 => "360P",
        VideoQuality.P480 => "480P",
        VideoQuality.P720 => "720P",
        VideoQuality.P1080 => "1080P",
        VideoQuality.P1080Plus => "1080P+",
        VideoQuality.P1080F60 => "1080P60",
        VideoQuality.K4 => "4K",
        _ => c.Qn.ToString(CultureInfo.InvariantCulture),
    };

    private static IEnumerable<Scenario> Scenarios()
    {
        // Real start history of one host from quality.json: zero-rate artefacts and a slow evening.
        double[] lockedHistory = [0.3, 0.25, 0.04, 0.12, 6.26, 2.85];

        yield return new Scenario("stable-high", "40 Mbps throughout, no history", 600, _ => 40)
        {
            Expect = r =>
            [
                (r.FirstReach(K4) is <= 30, "reaches 4K within 30 s"),
                (r.Switches.Count <= 3, "at most 3 switches"),
                (r.StallSeconds <= 0.5, "no stall"),
            ],
        };

        yield return new Scenario("stable-low", "1.6 Mbps throughout, no history (start assumes 6 Mbps)", 600, _ => 1.6)
        {
            Expect = r =>
            [
                (r.MaxReversals(600) <= 1, "at most one change of direction per 10 min"),
                (r.ShareAtOrAbove(P720, 60, 600) >= 0.9, "720P or better 90% of the time after the first minute"),
                (r.ShareAbove(P720, 120, 600) <= 0.1, "does not keep trying tiers the link cannot feed"),
                (r.StallSeconds <= 8, "at most 8 s of stalls"),
            ],
        };

        yield return new Scenario("drop", "30 Mbps, falls to 1.5 Mbps at 60 s", 900, t => t < 60 ? 30 : 1.5)
        {
            Expect = r =>
            [
                (r.FirstAtOrBelowAfter(P720, 60) is not null, "steps down to 720P or lower"),
                (r.StallSecondsBetween(60, 900) <= 8, "at most 8 s of stalls after the drop"),
                (r.LongestStall <= 4, "no single stall longer than 4 s"),
                (r.MaxReversals(600) <= 2, "at most two changes of direction per 10 min"),
            ],
        };

        yield return new Scenario("drop-recover", "30 Mbps, 1.5 Mbps from 60 s to 420 s, then 30 Mbps", 1200, t => t is >= 60 and < 420 ? 1.5 : 30)
        {
            Expect = r =>
            [
                (r.FirstReachAfter(P1080F60, 420) is { } u && u - 420 <= 90, "back at 1080P60 or better within 90 s of the recovery"),
                (r.ShareAtOrAbove(P1080F60, 540, 1200) >= 0.9, "1080P60 or better 90% of the time from 2 min after the recovery"),
                (r.StallSecondsBetween(60, 420) <= 8, "at most 8 s of stalls while the link is slow"),
                (r.MaxReversals(600) <= 3, "at most three changes of direction per 10 min"),
            ],
        };

        var jitter = new Random(7);
        var jitterNoise = Enumerable.Range(0, 1300).Select(_ => jitter.NextDouble() * 2 - 1).ToArray();
        yield return new Scenario("threshold-jitter", "6 Mbps +-2.5 (30 s period) +-1 noise: between 1080P60 and 4K; probes read 3x the feed", 1200,
            t => Math.Max(0.5, 6 + 2.5 * Math.Sin(2 * Math.PI * t / 30) + jitterNoise[(int)t]))
        {
            ProbeBias = 3,
            Expect = r =>
            [
                (r.MaxReversals(600) <= 2, "at most two changes of direction per 10 min"),
                (r.AdjacentFlips(600) <= 1, "at most one up-and-back-down between neighbours per 10 min"),
                (r.StallSeconds <= 6, "at most 6 s of stalls"),
                (r.ShareAtOrAbove(P1080F60, 120, 1200) >= 0.7, "1080P60, which 6 Mbps carries, 70% of the time after two minutes"),
                (r.Switches.Count(s => s.To == K4) <= 2, "4K, which 6 Mbps does not carry, is tried at most twice"),
            ],
        };

        var tight = new Random(11);
        var tightNoise = Enumerable.Range(0, 1300).Select(_ => tight.NextDouble() * 2 - 1).ToArray();
        yield return new Scenario("threshold-jitter-tight", "5.4 Mbps +-2 (20 s period) +-1.5 noise: at the 1080P60 threshold; probes read 3x", 1200,
            t => Math.Max(0.3, 5.4 + 2 * Math.Sin(2 * Math.PI * t / 20) + 1.5 * tightNoise[(int)t]))
        {
            ProbeBias = 3,
            Expect = r =>
            [
                (r.MaxReversals(600) <= 2, "at most two changes of direction per 10 min"),
                (r.AdjacentFlips(600) <= 1, "at most one up-and-back-down between neighbours per 10 min"),
                (r.StallSeconds <= 6, "at most 6 s of stalls"),
                (r.ShareAtOrAbove(P1080Plus, 60, 1200) >= 0.9, "1080P+ or better 90% of the time after the first minute"),
            ],
        };

        yield return new Scenario("periodic-outage", "3 Mbps with a 5 s outage every 30 s (2.5 Mbps on average)", 900,
            t => t % 30 < 5 ? 0 : 3)
        {
            Expect = r =>
            [
                (r.MaxReversals(600) <= 2, "at most two changes of direction per 10 min"),
                (r.StallSecondsBetween(120, 900) <= 6, "at most 6 s of stalls once settled"),
                (r.ShareAtOrAbove(P1080, 120, 900) >= 0.8, "1080P or better 80% of the time once settled"),
            ],
        };

        yield return new Scenario("no-samples-at-start", "25 Mbps, mpv reports no download rate for the first 20 s", 300, _ => 25)
        {
            FeedUnknownUntil = 20,
            Expect = r =>
            [
                (r.Switches.Count(s => !s.Up) == 0, "no step down"),
                (r.FirstReach(P1080F60) is <= 60, "1080P60 or better within 60 s"),
            ],
        };

        yield return new Scenario("pause-and-seeks", "20 Mbps; pause 5 min at 60 s, then a seek every 12 s from 420 s to 600 s", 1500, _ => 20)
        {
            Events =
            [
                (60, SimEvent.Pause), (360, SimEvent.Play),
                .. Enumerable.Range(0, 16).Select(i => (420.0 + i * 12, SimEvent.Seek)),
            ],
            Expect = r =>
            [
                (r.Switches.Count(s => !s.Up) == 0, "no step down from pauses or seeks"),
                (r.ShareAtOrAbove(K4, 120, 1500) >= 0.95, "4K 95% of the time after the first two minutes"),
                (r.Switches.Count <= 3, "at most 3 switches"),
            ],
        };

        yield return new Scenario("buffer-full", "6.5 Mbps steady on a 30 min video: the cache fills and goes idle; probes read 3x", 1800, _ => 6.5)
        {
            ProbeBias = 3,
            InitialHistory = new ThroughputHistory { StartMbps = [6.5, 6.5, 6.5], UpdatedAt = SimPlayer.Epoch },
            Expect = r =>
            [
                (r.Switches.Count(s => s.To == K4) <= 1, "4K, which the link cannot feed, is tried at most once"),
                (r.MaxReversals(600) <= 2, "at most two changes of direction per 10 min"),
                (r.StallSeconds <= 6, "at most 6 s of stalls"),
                (r.ShareAtOrAbove(P1080F60, 60, 1800) >= 0.9, "1080P60 90% of the time after the first minute"),
            ],
        };

        yield return new Scenario("capped-connection", "a host capping one connection at 5.7 Mbps (as in the logs) while probes read 80 Mbps", 1200, _ => 5.7)
        {
            ProbeBias = 14,
            Expect = r =>
            [
                (r.ShareAtOrAbove(P1080F60, 60, 1200) >= 0.9, "1080P60 90% of the time after the first minute"),
                (r.Switches.Count(s => s.To == K4) <= 1, "4K, which the cap does not carry, is tried at most once"),
                (r.StallSeconds <= 4, "at most 4 s of stalls"),
            ],
        };

        yield return new Scenario("node-slow", "30 Mbps link; the node serves 1.2 Mbps from 120 s, another node serves fully", 600, _ => 30)
        {
            NodeFactor = (t, node) => node == 0 && t >= 120 ? 0.04 : 1,
            Expect = r =>
            [
                (r.NodeSwitches >= 1, "the node is switched"),
                (r.ShareAtOrAbove(P1080F60, 240, 600) >= 0.9, "1080P60 or better 90% of the time from 2 min after the slowdown"),
                (r.StallSecondsBetween(120, 600) <= 6, "at most 6 s of stalls"),
            ],
        };

        yield return new Scenario("locked-history", "30 Mbps; start history 0.04-6.3 Mbps from quality.json; three 4 min videos", 720, _ => 30)
        {
            InitialHistory = new ThroughputHistory { StartMbps = lockedHistory, UpdatedAt = SimPlayer.Epoch },
            VideoSeconds = 240,
            Expect = r =>
            [
                (r.FirstReach(P1080F60) is <= 20, "first video: 1080P60 or better within 20 s"),
                (r.StartTiers.Skip(1).All(s => Rank(s) >= Rank(P1080)), "later videos start at 1080P or better"),
                (r.ShareAtOrAbove(P1080F60, 0, 720) >= 0.85, "1080P60 or better 85% of the time over all three videos"),
            ],
        };
    }

    private static void Report(Scenario scenario, SimResult r)
    {
        Console.WriteLine();
        Console.WriteLine($"-- {scenario.Name}: {scenario.Description}");
        var tiers = string.Join(", ", r.TierSeconds.OrderByDescending(e => Rank(e.Key)).Where(e => e.Value >= 0.5)
            .Select(e => FormattableString.Invariant($"{Label(e.Key)} {e.Value:0}s")));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"   switches {r.Switches.Count} (up {r.Switches.Count(s => s.Up)}, down {r.Switches.Count(s => !s.Up)}), node switches {r.NodeSwitches}, reversals/10min {r.MaxReversals(600)}, neighbour flips/10min {r.AdjacentFlips(600)}, stalls {r.StallSeconds:0.0}s in {r.StallCount}, starts {string.Join('/', r.StartTiers.Select(Label))}"));
        Console.WriteLine($"   time at tier: {tiers}");
        var trace = string.Join("; ", r.Switches.Take(12).Select(s => FormattableString.Invariant($"{s.At:0}s {Label(s.From)}>{Label(s.To)}")));
        Console.WriteLine($"   trace: {trace}{(r.Switches.Count > 12 ? $"; ... (+{r.Switches.Count - 12})" : string.Empty)}");
        foreach (var (ok, name) in scenario.Expect(r))
        {
            if (!ok)
            {
                _failures++;
            }
            Console.WriteLine($"  [{(ok ? "ok" : "FAIL")}] {scenario.Name}: {name}");
        }
    }
}

internal enum SimEvent
{
    Pause,
    Play,
    Seek,
}

internal sealed record Scenario(string Name, string Description, double Seconds, Func<double, double> LinkMbps)
{
    /// <summary>Share of the link a node delivers, by time and node index (0 = the first node).</summary>
    public Func<double, int, double> NodeFactor { get; init; } = (_, _) => 1;

    /// <summary>A probe reads this many times the rate the playing stream would get: a short burst on a fresh connection.</summary>
    public double ProbeBias { get; init; } = 1.3;

    public double FeedUnknownUntil { get; init; }

    public (double At, SimEvent Event)[] Events { get; init; } = [];

    /// <summary>The start history as quality.json holds it when the scenario begins.</summary>
    public ThroughputHistory? InitialHistory { get; init; }

    /// <summary>Length of each video; the scenario plays videos back to back. Defaults to one video as long as the scenario.</summary>
    public double? VideoSeconds { get; init; }

    public Func<SimResult, (bool Ok, string Name)[]> Expect { get; init; } = _ => [];
}

internal sealed record SimSwitch(double At, QualityCandidate From, QualityCandidate To, string Reason)
{
    public bool Up => To.Mbps > From.Mbps;
}

internal sealed class SimResult
{
    public List<SimSwitch> Switches { get; } = [];

    public List<(double At, QualityCandidate Tier)> Timeline { get; } = [];

    public Dictionary<QualityCandidate, double> TierSeconds { get; } = [];

    public List<(double From, double To)> Stalls { get; } = [];

    public List<QualityCandidate> StartTiers { get; } = [];

    public int NodeSwitches { get; set; }

    public double StallSeconds => Stalls.Sum(s => s.To - s.From);

    public int StallCount => Stalls.Count;

    public double LongestStall => Stalls.Count == 0 ? 0 : Stalls.Max(s => s.To - s.From);

    public double StallSecondsBetween(double from, double to) =>
        Stalls.Sum(s => Math.Max(0, Math.Min(s.To, to) - Math.Max(s.From, from)));

    public double? FirstReach(QualityCandidate tier) => FirstReachAfter(tier, 0);

    public double? FirstReachAfter(QualityCandidate tier, double after) =>
        Timeline.Where(e => e.At >= after - 1e-9 && AutoQualitySimulation.Rank(e.Tier) >= AutoQualitySimulation.Rank(tier)).Select(e => (double?)e.At).FirstOrDefault()
        ?? (TierAt(after) is { } t && AutoQualitySimulation.Rank(t) >= AutoQualitySimulation.Rank(tier) ? after : null);

    public double? FirstAtOrBelowAfter(QualityCandidate tier, double after) =>
        Timeline.Where(e => e.At >= after && AutoQualitySimulation.Rank(e.Tier) <= AutoQualitySimulation.Rank(tier)).Select(e => (double?)e.At).FirstOrDefault();

    public double ShareAtOrAbove(QualityCandidate tier, double from, double to) => Share(from, to, t => AutoQualitySimulation.Rank(t) >= AutoQualitySimulation.Rank(tier));

    public double ShareAbove(QualityCandidate tier, double from, double to) => Share(from, to, t => AutoQualitySimulation.Rank(t) > AutoQualitySimulation.Rank(tier));

    /// <summary>Most changes of direction (an up followed by a down or the reverse) within any window of this length.</summary>
    public int MaxReversals(double window)
    {
        var turns = new List<double>();
        for (var i = 1; i < Switches.Count; i++)
        {
            if (Switches[i].Up != Switches[i - 1].Up)
            {
                turns.Add(Switches[i].At);
            }
        }
        return MaxInWindow(turns, window);
    }

    /// <summary>Most step ups that were undone by a step down from the same tier within two minutes, within any window.</summary>
    public int AdjacentFlips(double window)
    {
        var flips = new List<double>();
        for (var i = 1; i < Switches.Count; i++)
        {
            if (Switches[i - 1].Up && !Switches[i].Up && Switches[i].From == Switches[i - 1].To && Switches[i].At - Switches[i - 1].At <= 120)
            {
                flips.Add(Switches[i].At);
            }
        }
        return MaxInWindow(flips, window);
    }

    private static int MaxInWindow(List<double> times, double window)
    {
        var best = 0;
        for (var i = 0; i < times.Count; i++)
        {
            best = Math.Max(best, times.Count(t => t >= times[i] && t < times[i] + window));
        }
        return best;
    }

    private QualityCandidate? TierAt(double at) => Timeline.LastOrDefault(e => e.At <= at).Tier;

    private double Share(double from, double to, Func<QualityCandidate, bool> match)
    {
        double total = 0, hit = 0;
        for (var i = 0; i < Timeline.Count; i++)
        {
            var start = Math.Max(Timeline[i].At, from);
            var end = Math.Min(i + 1 < Timeline.Count ? Timeline[i + 1].At : to, to);
            if (end > start)
            {
                total += end - start;
                hit += match(Timeline[i].Tier) ? end - start : 0;
            }
        }
        return total > 0 ? hit / total : 0;
    }
}

/// <summary>
/// The player, the network and the steps of <c>PlaybackController</c> that feed and obey the automatic mode.
/// mpv is modelled as one download into a cache of 256 MiB (as configured), reporting <c>cache-speed</c> over the
/// last second and <c>demuxer-cache-idle</c> a second after reading stopped; a load, seek or switch reads its first
/// second at 30% of the rate while the connection starts.
/// </summary>
internal sealed class SimPlayer
{
    private const long TickMs = 100;
    private const double CacheMegabits = 256 * 8 * 1.048576;
    private const double ResumeAfterSeconds = 1;
    private static readonly CdnStallDetectorOptions StallOptions = new();
    internal static readonly DateTimeOffset Epoch =new(2026, 11, 20, 20, 0, 0, TimeSpan.Zero);

    private readonly Scenario _s;
    private readonly SimResult _r = new();
    private readonly AutoQualityMonitor _auto = new();
    private readonly List<PlaybackHealthSample> _samples = [];
    private readonly List<TimeSpan> _rebuffers = [];
    private readonly Queue<(long At, double Megabits)> _downloads = new();
    private ThroughputHistory? _history;

    private long _now;
    private double _videoStart;
    private double _duration;
    private double _position;
    private double _buffer;
    private bool _userPlaying = true;
    private bool _buffering;
    private long _bufferingSince;
    private long _stallStartedAt;
    private long _rebufferStartedAt;
    private long _seekingUntil;
    private long _lastSeekAt;
    private bool _reading = true;
    private long _idleSince;
    private long _connectedAt;
    private long _loadedAt;
    private bool _frameSinceLoad;
    private long _lastSampleAt;
    private long _lastHealthAt;
    private int _node;
    private int _alternatives = 1;
    private long _lastStallAt = -1_000_000;
    private (QualityCandidate Target, long At)? _probe;
    private (QualityCandidate Target, double Buffer, long At)? _switch;
    private QualityCandidate _playing = AutoQualitySimulation.P1080;

    public SimPlayer(Scenario scenario)
    {
        _s = scenario;
        _history = scenario.InitialHistory;
    }

    private double T => _now / 1000.0;

    private bool Playing => _userPlaying && _now >= _seekingUntil && _frameSinceLoad && !_buffering;

    private bool CachedToEnd => _position + _buffer >= _duration - 0.05;

    public SimResult Run()
    {
        StartVideo();
        var events = new Queue<(double At, SimEvent Event)>(_s.Events.OrderBy(e => e.At));
        var end = (long)(_s.Seconds * 1000);
        for (_now = 0; _now < end; _now += TickMs)
        {
            while (events.Count > 0 && events.Peek().At <= T + 1e-9)
            {
                Apply(events.Dequeue().Event);
            }
            Download();
            Play();
            if (_position >= _duration - 1e-6 && _now < end - TickMs)
            {
                StartVideo();
            }
            if (_probe is { } probe && _now - probe.At >= 1000)
            {
                _probe = null;
                var rate = _s.LinkMbps(T) * _s.NodeFactor(T, _node) * _s.ProbeBias;
                _auto.OnProbeResult(probe.Target, rate, _now);
                DecideAutoQuality();
            }
            if (_now - _lastHealthAt >= 500)
            {
                _lastHealthAt = _now;
                HealthTick();
            }
        }

        if (_buffering && _userPlaying)
        {
            _r.Stalls.Add((_stallStartedAt / 1000.0, T));
        }
        for (var i = 0; i < _r.Timeline.Count; i++)
        {
            var span = (i + 1 < _r.Timeline.Count ? _r.Timeline[i + 1].At : _s.Seconds) - _r.Timeline[i].At;
            _r.TierSeconds[_r.Timeline[i].Tier] = _r.TierSeconds.GetValueOrDefault(_r.Timeline[i].Tier) + span;
        }
        return _r;
    }

    private void StartVideo()
    {
        _videoStart = T;
        _duration = _s.VideoSeconds ?? _s.Seconds;
        _position = 0;
        _auto.ResetPlayback();
        _auto.Candidates = AutoQualitySimulation.Ladder;
        var (pick, _) = AutoQuality.ChooseInitial(AutoQualitySimulation.Ladder, AutoQualitySimulation.Preference,
            AutoQualityMemory.StartEstimate(_history, Epoch + TimeSpan.FromMilliseconds(_now)), null);
        _auto.Current = pick;
        _playing = pick!;
        _r.StartTiers.Add(pick!);
        _r.Timeline.Add((T, pick!));
        _node = 0;
        _alternatives = 1;
        Load();
    }

    /// <summary>A new file or node: an empty cache, a fresh connection.</summary>
    private void Load()
    {
        _buffer = 0;
        _reading = true;
        _downloads.Clear();
        _connectedAt = _loadedAt = _now;
        _frameSinceLoad = false;
        _buffering = false;
        _samples.Clear();
        _rebuffers.Clear();
        _switch = null;
        _probe = null;
        _auto.OnLoad(_now);
    }

    private void Apply(SimEvent e)
    {
        switch (e)
        {
            case SimEvent.Pause:
                EndStall();
                _userPlaying = false;
                break;
            case SimEvent.Play:
                _userPlaying = true;
                break;
            case SimEvent.Seek:
                CompleteSwitch();
                EndStall();
                _position = Math.Min(_duration - 1, _position + 30);
                _buffer = 0;
                _reading = true;
                _downloads.Clear();
                _connectedAt = _now;
                _seekingUntil = _now + 300;
                _lastSeekAt = _now;
                _samples.Clear();
                _auto.OnSeek(_now);
                break;
        }
    }

    private double Rate()
    {
        var rate = _s.LinkMbps(T) * _s.NodeFactor(T, _node);
        return _now - _connectedAt < 1000 ? rate * 0.3 : rate;
    }

    private void Download()
    {
        var dt = TickMs / 1000.0;
        double megabits = 0;
        if (_switch is { } op)
        {
            megabits = Rate() * dt;
            _switch = op with { Buffer = op.Buffer + megabits / op.Target.Mbps };
        }
        else
        {
            var limit = CacheMegabits / _playing.Mbps;
            if (!_reading && _buffer <= limit - 2 && !CachedToEnd)
            {
                _reading = true;
            }
            if (_reading)
            {
                megabits = Rate() * dt;
                _buffer += megabits / _playing.Mbps;
                if (_buffer >= limit || CachedToEnd)
                {
                    _buffer = Math.Min(Math.Min(_buffer, limit), _duration - _position);
                    _reading = false;
                    _idleSince = _now;
                }
            }
        }
        _downloads.Enqueue((_now, megabits));
        while (_downloads.Count > 0 && _now - _downloads.Peek().At >= 1000)
        {
            _downloads.Dequeue();
        }
    }

    private void Play()
    {
        var dt = TickMs / 1000.0;
        if (_switch is { } op && (op.Buffer >= 2 && _now - op.At >= 1000 || _now - op.At >= 10_000))
        {
            CompleteSwitch();
        }
        if (!_frameSinceLoad)
        {
            if (_buffer >= 0.5 && _now - _loadedAt >= 500)
            {
                _frameSinceLoad = true;
                _auto.OnFirstFrame(_now);
            }
            return;
        }
        if (!_userPlaying || _now < _seekingUntil)
        {
            return;
        }
        if (_buffering)
        {
            if (_buffer >= ResumeAfterSeconds || CachedToEnd)
            {
                EndStall();
            }
            return;
        }
        var step = Math.Min(dt, _buffer);
        _position += step;
        _buffer -= step;
        if (_buffer <= 1e-9 && _position < _duration - 1e-6)
        {
            _buffering = true;
            _bufferingSince = _stallStartedAt = _now;
            OnBufferingChanged(true);
        }
    }

    private void EndStall()
    {
        if (!_buffering)
        {
            return;
        }
        _buffering = false;
        _bufferingSince = 0;
        _r.Stalls.Add((_stallStartedAt / 1000.0, T));
        OnBufferingChanged(false);
    }

    private void OnBufferingChanged(bool buffering)
    {
        if (buffering)
        {
            if (_frameSinceLoad && _now >= _seekingUntil && _userPlaying && _now - _lastSeekAt >= 10_000)
            {
                _rebufferStartedAt = _now;
                _auto.OnRebuffer(_now, began: true);
                _rebuffers.RemoveAll(t => _now - t.TotalMilliseconds > StallOptions.RebufferWindow.TotalMilliseconds);
                _rebuffers.Add(TimeSpan.FromMilliseconds(_now));
            }
            return;
        }
        if (_rebufferStartedAt > 0)
        {
            _rebufferStartedAt = 0;
            _auto.OnRebuffer(_now, began: false);
        }
    }

    private void HealthTick()
    {
        if (_switch is not null)
        {
            return;
        }
        if (!_frameSinceLoad)
        {
            if (_userPlaying && _now - _loadedAt >= 6000)
            {
                HandleStall(slowFeed: false);
            }
            return;
        }
        if (_buffering && _userPlaying)
        {
            var confirm = _now - _lastSeekAt < StallOptions.EmptyBufferConfirmAfterSeek.TotalMilliseconds
                ? StallOptions.EmptyBufferConfirmAfterSeek
                : StallOptions.EmptyBufferConfirm;
            if (_now - _bufferingSince >= confirm.TotalMilliseconds)
            {
                HandleStall(slowFeed: true);
                return;
            }
        }
        if (CdnStallDetector.IsRebufferingRepeatedly(_rebuffers, TimeSpan.FromMilliseconds(_now), StallOptions))
        {
            HandleStall(slowFeed: true);
            return;
        }
        if (_now - _lastSampleAt >= StallOptions.SampleInterval.TotalMilliseconds)
        {
            _lastSampleAt = _now;
            OnPlayerStats();
            if (_switch is not null)
            {
                return;
            }
            if (CachedToEnd)
            {
                _samples.Clear();
            }
            else
            {
                _samples.Add(new PlaybackHealthSample(TimeSpan.FromMilliseconds(_now), _position, _buffer, _userPlaying && !_buffering, _now < _seekingUntil));
                if (_samples.Count > StallOptions.MaximumSamples)
                {
                    _samples.RemoveAt(0);
                }
                if (CdnStallDetector.ShouldPreemptivelyRecover(_samples, StallOptions))
                {
                    HandleStall(slowFeed: true);
                }
            }
        }
    }

    private void OnPlayerStats()
    {
        var feed = T - _videoStart < _s.FeedUnknownUntil ? -1 : _downloads.Sum(d => d.Megabits) * 1_000_000 / 8;
        var idle = !_reading && _now - _idleSince >= 1000;
        var stats = new PlayerStats(feed, 0, 0, idle);
        _auto.AddSample(_now, stats, _buffer, CachedToEnd, 1, false);
        if (_auto.TakeStartSample(_now) is { } start)
        {
            _history = AutoQualityMemory.AddStart(_history, start, Epoch + TimeSpan.FromMilliseconds(_now));
        }
        DecideAutoQuality();
    }

    private void DecideAutoQuality()
    {
        if (_switch is not null)
        {
            return;
        }
        var inputs = _auto.BuildInputs(_now, AutoQualitySimulation.Preference, 1, _userPlaying, _now < _seekingUntil, _lastSeekAt,
            _duration - _position, nodeSwitchAvailable: true);
        if (inputs is null)
        {
            return;
        }
        var decision = AutoQuality.Decide(inputs);
        if (decision.Target is not { } target)
        {
            return;
        }
        if (decision.Action == AutoQualityAction.Switch)
        {
            ApplyAutoSwitch(target, decision.Reason);
        }
        else if (decision.Action == AutoQualityAction.Probe && _auto.TryBeginProbe(_now))
        {
            _probe = (target, _now);
        }
    }

    private void ApplyAutoSwitch(QualityCandidate target, string reason)
    {
        if (_auto.Current is not { } from)
        {
            return;
        }
        _auto.OnSwitch(target, down: target.Mbps < from.Mbps, device: false, _now);
        _r.Switches.Add(new SimSwitch(T, from, target, reason));
        _switch = (target, 0, _now);
        _connectedAt = _now;
        _probe = null;
    }

    private void CompleteSwitch()
    {
        if (_switch is not { } op)
        {
            return;
        }
        _switch = null;
        _playing = op.Target;
        _buffer = Math.Min(op.Buffer, _duration - _position);
        _reading = !CachedToEnd;
        _r.Timeline.Add((T, op.Target));
        _samples.Clear();
        _rebuffers.Clear();
        _loadedAt = _now;
        _auto.OnLoad(_now, sameHost: true);
        _auto.OnFirstFrame(_now);
    }

    private void HandleStall(bool slowFeed)
    {
        if (slowFeed && TryStepDownOnStall())
        {
            return;
        }
        var cooldown = _now - _lastStallAt < 7000;
        if (!cooldown && _alternatives > 0)
        {
            _lastStallAt = _now;
            _alternatives--;
            _node++;
            _r.NodeSwitches++;
            EndStall();
            Load();
            return;
        }
        if (!cooldown && !_auto.NodeLeverSpent)
        {
            _lastStallAt = _now;
            _auto.NodeLeverSpent = true;
            if (slowFeed && TryStepDownOnStall())
            {
                return;
            }
        }
        _bufferingSince = _bufferingSince > 0 ? _now : 0;
        _samples.Clear();
        _rebuffers.Clear();
    }

    private bool TryStepDownOnStall()
    {
        var inputs = _auto.BuildInputs(_now, AutoQualitySimulation.Preference, 1, _userPlaying, _now < _seekingUntil, _lastSeekAt,
            _duration - _position, nodeSwitchAvailable: true);
        if (inputs is null || AutoQuality.StallStepDown(inputs) is not { } target)
        {
            return false;
        }
        ApplyAutoSwitch(target, "stall");
        return true;
    }
}
