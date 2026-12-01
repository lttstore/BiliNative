using System.Net;
using BiliNative.Network.Cdn;
using BiliNative.Network.Media;
using BiliNative.Network.Models;
using BiliNative.Network.Playback;

namespace BiliNative.Cdn.Smoke;

/// <summary>Network-free checks of URL rules, selection policy and session flows (fake CDN).</summary>
internal static partial class OfflineChecks
{
    private const string Akam = "upos-hz-mirrorakam.akamaized.net";
    private const string AliOv = "upos-sz-mirroraliov.bilivideo.com";
    private const string Cos = "upos-sz-mirrorcos.bilivideo.com";
    private const string Hw = "upos-sz-mirrorhw.bilivideo.com";
    private const string TfHw = "upos-tf-all-hw.bilivideo.com";
    private const string TfTx = "upos-tf-all-tx.bilivideo.com";
    private const string Ali = "upos-sz-mirrorali.bilivideo.com";
    private const string CosOv = "upos-sz-mirrorcosov.bilivideo.com";

    // Signed query with characters a lossy URI round trip would alter: %2C, ~, '=' padding, empty values.
    private const string Query =
        "?e=ig8euxZM2rNcNbdlhoNvNC8BqJIzNbfqXBvEqxTEto8BTrNvN0GvT90W5JZMkX_YN0MvXg8gNEV4NC8xNEV4N03eN0B5tZlqNxTEto8BTrNvNeZVuJ10Kj_g2UB02J0mN0B5tZlqNCNEto8BTrNvNC7MTX502C8f2jmMQJ6mqF2fka1mqx6gqj0eN0B599M=" +
        "&uipk=5&nbs=1&deadline=1763300000&gen=playurlv2&os=aliovbv&oi=1234567890&trid=0000a1b2c3d4e5f6u&mid=0&platform=pc" +
        "&upsig=0123456789abcdef0123456789abcdef&uparams=e%2Cuipk%2Cnbs%2Cdeadline%2Cgen%2Cos%2Coi%2Ctrid%2Cmid%2Cplatform" +
        "&bvc=vod&nettype=0&orderid=0,3&buvid=&build=0&f=u_0_0&agrr=1&bw=253952&hdnts=exp=1763300000~hmac=abcdef&logo=80000000";

    private const string VideoPath = "/upgcxcode/65/46/244954665/244954665-1-100050.m4s";
    private const string AudioPath = "/upgcxcode/65/46/244954665/244954665-1-30280.m4s";

    private static int _failures;

    public static int Run()
    {
        _failures = 0;
        Console.WriteLine();
        Console.WriteLine("== Offline: URL rules");
        UrlRules();
        Console.WriteLine();
        Console.WriteLine("== Offline: selection policy");
        SelectionPolicy();
        Console.WriteLine();
        Console.WriteLine("== Offline: stall detector");
        StallDetector();
        Console.WriteLine();
        Console.WriteLine("== Offline: session flows (fake CDN)");
        SessionFlowsAsync().GetAwaiter().GetResult();
        Console.WriteLine();
        Console.WriteLine("== Offline: hosts that fail playback (fake CDN)");
        FailingHostsAsync().GetAwaiter().GetResult();
        Console.WriteLine();
        Console.WriteLine("== Offline: automatic quality");
        AutoQualityRules();
        Console.WriteLine();
        Console.WriteLine("== Offline: automatic quality simulation");
        _failures += AutoQualitySimulation.Run();
        Console.WriteLine();
        Console.WriteLine("== Offline: loading status");
        StallIndicatorRules();
        Console.WriteLine();
        Console.WriteLine("== Offline: resuming playback");
        ResumeRules();
        Console.WriteLine();
        Console.WriteLine("== Offline: chapters");
        ChapterRules();
        Console.WriteLine();
        Console.WriteLine("== Offline: links in text");
        TextLinkRules();
        return _failures;
    }

    private static void AutoQualityRules()
    {
        static QualityCandidate C(int qn, double mbps, int height, int fps, int codec = VideoCodec.Avc) =>
            new() { Qn = qn, CodecId = codec, Pixels = (long)height * height * 16 / 9, Fps = fps, Mbps = mbps };

        var p360 = C(VideoQuality.P360, 0.4, 360, 30);
        var p480 = C(VideoQuality.P480, 0.8, 480, 30);
        var p720 = C(VideoQuality.P720, 1.5, 720, 30);
        var p720f60 = C(VideoQuality.P720F60, 2.5, 720, 60);
        var p1080 = C(VideoQuality.P1080, 2.8, 1080, 30);
        var p1080plus = C(VideoQuality.P1080Plus, 5, 1080, 30);
        var p1080f60 = C(VideoQuality.P1080F60, 6, 1080, 60);
        var k4 = C(VideoQuality.K4, 15, 2160, 30);
        List<QualityCandidate> ladder = [p360, p480, p720, p720f60, p1080, p1080plus, p1080f60, k4];

        // Tier order per preference step.
        string Order(int preference) => string.Join(' ', ladder.OrderByDescending(c => QualityLadder.Score(c, preference)).Take(5).Select(c => c.Qn));
        Check(Order(0) == "116 74 120 112 80", "frame rate first: 1080P60 > 720P60 > 4K > 1080P+ > 1080P");
        Check(Order(1) == "116 120 74 112 80", "default: 1080P60 > 4K > 720P60 > 1080P+ > 1080P");
        Check(Order(2) == "120 116 112 74 80", "balanced: 4K > 1080P60 > 1080P+ > 720P60 > 1080P");
        Check(Order(3) == "120 116 112 80 74", "leaning to resolution: 4K > 1080P60 > 1080P+ > 1080P > 720P60");
        Check(Order(4) == "120 112 116 80 74", "resolution first: 4K > 1080P+ > 1080P60 > 1080P > 720P60");
        Check(!QualityLadder.IsAutomatic(VideoQuality.Hdr) && !QualityLadder.IsAutomatic(VideoQuality.DolbyVision) &&
              !QualityLadder.IsAutomatic(VideoQuality.K8) && !QualityLadder.IsAutomatic(VideoQuality.AiRepair) && QualityLadder.IsAutomatic(VideoQuality.K4),
            "HDR, Dolby Vision, 8K and AI repair are never chosen automatically");

        // Start-up.
        Check(AutoQuality.ChooseInitial(ladder, 3, null, null).Pick == p1080, "no history: starts at 1080P, not at the top");
        Check(AutoQuality.ChooseInitial(ladder, 3, null, 4).Pick == p720, "no history: a low CDN benchmark figure lowers the start");
        Check(AutoQuality.ChooseInitial(ladder, 3, null, 500).Pick == p1080, "no history: a high CDN benchmark figure does not raise the start");
        Check(AutoQuality.ChooseInitial(ladder, 1, 80, null).Pick == p1080f60 && AutoQuality.ChooseInitial(ladder, 3, 80, null).Pick == k4,
            "measured 80 Mbps: starts at the top tier of the preference");
        Check(AutoQuality.ChooseInitial(ladder, 3, 8, null).Pick == p1080plus, "measured 8 Mbps: 70% carries 1080P+ but not 1080P60");
        Check(AutoQuality.ChooseInitial(ladder, 3, 0.3, null).Pick == p360, "nothing fits: the lightest stream");

        AutoQualityInputs Base(QualityCandidate current) => new()
        {
            Candidates = ladder,
            Current = current,
            Preference = 3,
            SinceFirstFrameSeconds = 60,
            Switches = 1,
            BufferSeconds = 30,
        };

        // Stepping down.
        var draining = Base(k4) with { FeedMbps = 8, BufferSeconds = 4, BufferDeltaSeconds = -2, SlowFeedSamples = 2 };
        var down = AutoQuality.Decide(draining);
        Check(down.Action == AutoQualityAction.Switch && down.Target == p1080plus && down.Reason.StartsWith("feed 8.0 Mbps < 15.0 Mbps", StringComparison.Ordinal),
            $"draining buffer at a slow feed steps down to what 70% of the feed carries ({down.Reason})");
        Check(AutoQuality.Decide(draining with { SlowFeedSamples = 1 }).Action == AutoQualityAction.None, "one slow sample is not enough above 3 s of buffer");
        Check(AutoQuality.Decide(draining with { SlowFeedSamples = 1, BufferSeconds = 2 }).Action == AutoQualityAction.Switch, "below 3 s of buffer one slow sample is");
        Check(AutoQuality.Decide(draining with { BufferSeconds = 30 }).Action == AutoQualityAction.None, "a slow feed with 30 s buffered waits");
        Check(AutoQuality.Decide(draining with { FeedMbps = 14.5 }).Action == AutoQualityAction.None, "a feed within 5% of the bitrate does not step down");
        Check(AutoQuality.Decide(draining with { BufferFull = true }).Action == AutoQualityAction.None, "a full buffer's feed is not evidence");
        Check(AutoQuality.Decide(draining with { Seeking = true }).Action == AutoQualityAction.None &&
              AutoQuality.Decide(draining with { SinceSeekSeconds = 2 }).Action == AutoQualityAction.None &&
              AutoQuality.Decide(draining with { Playing = false }).Action == AutoQualityAction.None,
            "nothing switches while seeking, right after a seek or while paused");
        Check(AutoQuality.Decide(draining with { Speed = 2, Current = p1080f60, FeedMbps = 8.4, BufferSeconds = 2 }).Target == p1080,
            "at 2x speed every stream needs twice its bitrate");

        var waiting = Base(p1080f60) with { FeedMbps = 3, RebufferingSeconds = 1.5, BufferSeconds = 0 };
        Check(AutoQuality.Decide(waiting).Target == p720 &&
              AutoQuality.Decide(waiting with { RebufferingSeconds = 0.5, FeedMbps = null }).Action == AutoQualityAction.None,
            "a wait on an empty buffer of 1 s steps down");
        Check(AutoQuality.Decide(waiting with { FeedMbps = 9 }).Action == AutoQualityAction.None, "a wait with a healthy feed is not blamed on the bitrate");
        Check(AutoQuality.Decide(Base(p1080f60) with { FeedMbps = 5.5, RecentRebuffers = 2 }).Target == p1080, "two waits within a minute step down");
        Check(AutoQuality.Decide(waiting with { FeedMbps = null, RebufferingSeconds = 2 }).Target == p1080plus, "unknown feed: one tier lighter");

        // Quality or CDN node first.
        var starved = waiting with { FeedMbps = 1 };
        Check(AutoQuality.Decide(starved).Target == p360, "no node to switch to: quality goes as low as the feed demands");
        Check(AutoQuality.Decide(starved with { NodeSwitchAvailable = true }).Action == AutoQualityAction.None,
            "a feed too slow for 720P leaves the remedy to node switching while a node remains");
        Check(AutoQuality.Decide(waiting with { NodeSwitchAvailable = true }).Target == p720, "a feed that carries 720P or more steps quality down first");
        Check(AutoQuality.StepDownTarget(ladder, p1080f60, 0.2, 1, 3, false) is null, "a feed below every stream leaves quality alone");

        // Stepping up.
        var healthy = Base(p1080) with { FeedMbps = 40, CapacityMbps = 40, CapacitySamples = 20, CapacityVariation = 0.1, CapacityAgeSeconds = 2 };
        var probe = AutoQuality.Decide(healthy);
        Check(probe.Action == AutoQualityAction.Probe && probe.Target == k4, "throughput with headroom for a better stream asks for a probe of it first");
        var up = AutoQuality.Decide(healthy with { Probe = new QualityProbe(VideoQuality.K4, 40, 2) });
        Check(up.Action == AutoQualityAction.Switch && up.Target == k4 && up.Reason.StartsWith("throughput 40.0 Mbps over 20 samples >= 1.24 x bitrate", StringComparison.Ordinal),
            $"a probe confirming the node delivers it steps up ({up.Reason})");
        Check(AutoQuality.Decide(healthy with { Probe = new QualityProbe(VideoQuality.K4, 20, 2) }).Target == p1080f60,
            "a probe is taken at 60%: one too slow for its stream still vouches for a lighter one");
        Check(AutoQuality.Decide(healthy with { Probe = new QualityProbe(VideoQuality.K4, 40, 25), ProbeAllowed = false }).Action == AutoQualityAction.None,
            "a probe older than 20 s confirms nothing");
        Check(AutoQuality.Decide(healthy with { CapacityMbps = 12 }).Target == p1080f60 && AutoQuality.Decide(healthy with { CapacityMbps = 7 }).Target == p1080plus,
            "the sustained throughput decides how far: 1.24x the bitrate at 10% variation");
        Check(AutoQuality.Decide(healthy with { CapacityMbps = 7, CapacityVariation = 0.6 }).Action == AutoQualityAction.None &&
              AutoQuality.Decide(healthy with { CapacityMbps = 9, CapacitySamples = 2 }).Target == p1080plus,
            "a swinging throughput needs more headroom (1.44x at 60%), so does one of few samples (1.6x)");
        Check(AutoQuality.Decide(healthy with { FeedMbps = 5 }).Target == p1080plus, "no step up to a stream the latest feed does not carry");
        Check(AutoQuality.Decide(healthy with { CapacityAgeSeconds = 40 }).Action == AutoQualityAction.None, "a stale throughput with the cache reading waits for samples");
        Check(AutoQuality.Decide(healthy with { SinceFirstFrameSeconds = 15 }).Action == AutoQualityAction.None &&
              AutoQuality.Decide(healthy with { SinceFirstFrameSeconds = 25, LastSwitchDown = true }).Action == AutoQualityAction.None &&
              AutoQuality.Decide(healthy with { SinceFirstFrameSeconds = 35, LastSwitchDown = true }).Action == AutoQualityAction.Probe,
            "dwell: 20 s on a stream before stepping up, 30 s after a step down");
        Check(AutoQuality.Decide(healthy with { Switches = 0, SinceFirstFrameSeconds = 5, BufferSeconds = 6 }).Action == AutoQualityAction.Probe &&
              AutoQuality.Decide(healthy with { Switches = 0, SinceFirstFrameSeconds = 3, BufferSeconds = 6 }).Action == AutoQualityAction.None,
            "the first step up of a playback may come after 4 s");
        Check(AutoQuality.Decide(healthy with { BufferSeconds = 10 }).Action == AutoQualityAction.None, "stepping up needs 15 s buffered");
        Check(AutoQuality.Decide(healthy with { RecentRebuffers = 1 }).Action == AutoQualityAction.None &&
              AutoQuality.Decide(healthy with { LocalHitches = 1 }).Action == AutoQualityAction.None &&
              AutoQuality.Decide(healthy with { SinceSeekSeconds = 5 }).Action == AutoQualityAction.None &&
              AutoQuality.Decide(healthy with { RemainingSeconds = 20 }).Action == AutoQualityAction.None,
            "no step up after recent trouble or a seek, or near the end");
        Check(AutoQuality.Decide(healthy with { CachedToEnd = true, BufferFull = true, RemainingSeconds = 200 }).Target == k4,
            "a video cached to the end at a low tier still steps up");
        Check(AutoQuality.Decide(healthy with { BlockedQns = new HashSet<int> { VideoQuality.K4 } }).Target == p1080f60, "a tier that was just left is skipped");
        Check(AutoQuality.Decide(healthy with { ProbeAllowed = false }).Action == AutoQualityAction.None, "probes are paced");
        var full = Base(p1080) with { FeedMbps = 2.8, BufferSeconds = 58, BufferFull = true };
        Check(AutoQuality.Decide(full).Target == p1080plus && AutoQuality.Decide(full with { BufferFull = false, BufferSeconds = 40 }).Action == AutoQualityAction.None,
            "a full cache hides the throughput: one tier at a time, confirmed by a probe");
        Check(AutoQuality.Decide(full with { CapacityMbps = 5, CapacityAgeSeconds = 100 }).Action == AutoQualityAction.None &&
              AutoQuality.Decide(full with { CapacityMbps = 5, CapacityAgeSeconds = 400 }).Target == p1080plus,
            "with a full cache the last throughput bounds the step until it is 5 min old");
        Check(AutoQuality.Decide(full with { FailedQns = new HashSet<int> { VideoQuality.P1080Plus } }).Action == AutoQualityAction.None,
            "a tier whose step up failed is not tried again on a probe alone");
        Check(AutoQuality.Decide(Base(k4) with { FeedMbps = 40, CapacityMbps = 40, CapacityAgeSeconds = 2 }).Action == AutoQualityAction.None, "nothing to do at the top tier");
        Check(AutoQuality.Decide(Base(k4) with { FeedMbps = 40, CapacityMbps = 40, CapacityAgeSeconds = 2, Preference = 1 }).Target == p1080f60,
            "moving the preference to frame rate moves 4K to 1080P60");

        // A stall the CDN layer would answer with another node.
        Check(AutoQuality.StallStepDown(Base(k4) with { FeedMbps = 8 }) == p1080plus, "a stall with a feed below the bitrate steps quality down");
        Check(AutoQuality.StallStepDown(Base(k4) with { FeedMbps = 20 }) is null && AutoQuality.StallStepDown(Base(k4)) is null,
            "a stall with a feed that carries the stream, or no feed, is left to the node");
        Check(AutoQuality.StallStepDown(Base(k4) with { FeedMbps = 8, TrialFrom = p1080f60 }) == p1080f60 &&
              AutoQuality.Decide(Base(k4) with { FeedMbps = 6.5, BufferSeconds = 2, SlowFeedSamples = 1, TrialFrom = p1080f60 }).Target == p1080f60,
            "a step up failing on trial goes back to the stream it came from while the feed carries that");

        // What the monitor counts as a throughput sample.
        static PlayerStats Feed(double mbps, bool idle = false) => new(mbps * 1_000_000 / 8, 0, 0, idle);
        var monitor = new AutoQualityMonitor();
        monitor.ResetPlayback();
        monitor.Candidates = ladder;
        monitor.Current = p1080;
        monitor.OnLoad(0);
        monitor.OnFirstFrame(500);
        monitor.AddSample(1000, Feed(50), 2, false, 1, false);
        monitor.AddSample(3000, Feed(20), 8, false, 1, false);
        monitor.AddSample(5000, Feed(0), 14, false, 1, false);
        monitor.AddSample(7000, Feed(30), 20, false, 1, false);
        var sampled = monitor.BuildInputs(7000, 3, 1, true, false, 0, 600, false)!;
        Check(sampled is { CapacityMbps: 25, CapacitySamples: 2, FeedMbps: 25 },
            "the first 1.5 s of a stream and a zero rate while the buffer holds are not throughput samples");
        monitor.AddSample(9000, Feed(6, idle: true), 40, false, 1, false);
        monitor.AddSample(11000, Feed(6), 41, false, 1, false);
        monitor.AddSample(13000, Feed(0), 37, false, 1, false);
        Check(monitor.BuildInputs(13000, 3, 1, true, false, 0, 600, false) is { CapacitySamples: 3, FeedMbps: 15 },
            "samples while or right after the cache is idle are not either; a zero rate while the buffer drains is");
        Check(monitor.TakeStartSample(13000) == 25,"the start sample is the mean of the first two throughput samples");
        monitor.OnProbeResult(k4, 0, 13000);
        Check(monitor.BuildInputs(13000, 3, 1, true, false, 0, 600, false)!.Probe is null, "a probe that read nothing is a failed probe");

        monitor.OnSwitch(k4, down: false, device: false, 14000);
        monitor.OnSwitch(p1080f60, down: true, device: false, 30000);
        var failedTrial = monitor.BuildInputs(30000, 3, 1, true, false, 0, 600, false)!;
        Check(failedTrial.BlockedQns.Contains(VideoQuality.K4) && failedTrial.FailedQns.Contains(VideoQuality.K4) &&
              monitor.BuildInputs(149_000, 3, 1, true, false, 0, 600, false)!.BlockedQns.Contains(VideoQuality.K4) &&
              !monitor.BuildInputs(151_000, 3, 1, true, false, 0, 600, false)!.BlockedQns.Contains(VideoQuality.K4),
            "a step down within a minute of the step up fails it: 2 min away and no return on a probe alone");
        monitor.OnSwitch(k4, down: false, device: false, 160_000);
        monitor.OnSwitch(p1080f60, down: true, device: false, 170_000);
        Check(monitor.BuildInputs(409_000, 3, 1, true, false, 0, 600, false)!.BlockedQns.Contains(VideoQuality.K4) &&
              !monitor.BuildInputs(411_000, 3, 1, true, false, 0, 600, false)!.BlockedQns.Contains(VideoQuality.K4),
            "a second failure keeps away twice as long");
        monitor.OnSwitch(p1080, down: true, device: false, 300_000);
        Check(monitor.BuildInputs(300_000, 3, 1, true, false, 0, 600, false)!.BlockedQns.Contains(VideoQuality.P1080F60) &&
              !monitor.BuildInputs(361_000, 3, 1, true, false, 0, 600, false)!.BlockedQns.Contains(VideoQuality.P1080F60),
            "leaving a tier that played for longer keeps away for a minute");

        // The machine.
        var struggling = Base(k4) with { FeedMbps = 40, DesyncSamples = 3 };
        var device = AutoQuality.Decide(struggling);
        Check(device is { Action: AutoQualityAction.Switch, Device: true } && device.Target == p1080f60,
            "video falling behind audio moves to a stream with at most 60% of the pixels per second");
        Check(AutoQuality.Decide(Base(p1080f60) with { DroppedFrames = 20 }).Target == p1080plus && AutoQuality.Decide(Base(p1080f60) with { LocalHitches = 3 }).Device,
            "dropped frames and repeated freezes with data buffered count the same");
        Check(AutoQuality.Decide(struggling with { SinceFirstFrameSeconds = 5 }).Action == AutoQualityAction.None, "the decoder is not judged in the first 8 s");

        // What is remembered.
        var now = new DateTimeOffset(2026, 7, 20, 12, 0, 0, TimeSpan.Zero);
        ThroughputHistory? history = null;
        foreach (var sample in new double[] { 80, 90, 8, 85, 70, 95, 88 })
        {
            history = AutoQualityMemory.AddStart(history, sample, now);
        }
        Check(history!.Starts.Count == 6 && AutoQualityMemory.StartEstimate(history, now) == 86.5, "start estimate: the median of the last 6 starts, one slow start does not decide");
        var slower = history;
        for (var i = 0; i < 4; i++)
        {
            slower = AutoQualityMemory.AddStart(slower, 5, now);
        }
        Check(AutoQualityMemory.StartEstimate(slower, now) == 5, "a network that became slow takes over within four starts");
        Check(AutoQualityMemory.StartEstimate(history, now.AddHours(13)) is null &&
              AutoQualityMemory.StartEstimate(AutoQualityMemory.AddStart(history, 40, now.AddHours(13)), now.AddHours(13)) == 40,
            "each start ages out after 12 h, however often the history is added to");
        Check(AutoQualityMemory.AddStart(null, 0, now).Starts.Count == 0 && AutoQualityMemory.AddStart(null, double.NaN, now).Starts.Count == 0,
            "a zero or invalid rate is not kept");
        var legacy = System.Text.Json.JsonSerializer.Deserialize<ThroughputHistory>(
            """{"startMbps":[0.3,0.25,0.04,0.12,6.26,2.85],"updatedAt":"2026-07-20T12:00:00+00:00"}""",
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        var migrated = AutoQualityMemory.AddStart(legacy, 30, now);
        Check(AutoQualityMemory.StartEstimate(legacy, now) == 0.275 && AutoQualityMemory.StartEstimate(legacy, now.AddHours(13)) is null &&
              migrated is { StartMbps: null, Starts.Count: 1 } && AutoQualityMemory.StartEstimate(migrated, now) == 30,
            "the earlier format is read as starts at its update time until the first new start replaces it");

        var hevc4k = C(VideoQuality.K4, 12, 2160, 30, VideoCodec.Hevc);
        var strikes = AutoQualityMemory.AddStrike([], hevc4k, now);
        Check(AutoQualityMemory.IsAvoided(strikes, hevc4k, now.AddHours(23)) && !AutoQualityMemory.IsAvoided(strikes, hevc4k, now.AddHours(25)),
            "a stream the machine failed is avoided for a day");
        Check(AutoQualityMemory.IsAvoided(strikes, C(VideoQuality.K4, 20, 2160, 60, VideoCodec.Hevc), now) &&
              !AutoQualityMemory.IsAvoided(strikes, C(VideoQuality.P1080F60, 5, 1080, 60, VideoCodec.Hevc), now) && !AutoQualityMemory.IsAvoided(strikes, k4, now),
            "heavier streams of the same codec are avoided too; lighter ones and other codecs are not");
        strikes = AutoQualityMemory.AddStrike(strikes, hevc4k, now.AddDays(2));
        Check(strikes.Count == 1 && strikes[0].Strikes == 2 && AutoQualityMemory.IsAvoided(strikes, hevc4k, now.AddDays(3.9)) &&
              AutoQualityMemory.AddStrike(strikes, p1080, now.AddDays(40)).Count == 1,
            "a second strike avoids for two days; strikes are forgotten after a month");

        var playUrl = new PlayUrlInfo
        {
            AcceptQualities = [],
            Videos =
            [
                Video(VideoQuality.Hdr, VideoCodec.Hevc, 3840, 2160, "30", 14_000_000),
                Video(VideoQuality.K4, VideoCodec.Avc, 3840, 2160, "29.97", 15_000_000),
                Video(VideoQuality.K4, VideoCodec.Hevc, 3840, 2160, "29.97", 11_800_000),
                Video(VideoQuality.P1080F60, VideoCodec.Avc, 1920, 1080, "60", 5_800_000),
                Video(VideoQuality.P1080, VideoCodec.Avc, 0, 0, string.Empty, 2_600_000),
            ],
            Audios = [Video(AudioQuality.K192, 0, 0, 0, string.Empty, 200_000)],
            DolbyAudios = [],
            ProgressiveSegments = [],
        };
        var built = QualityLadder.Candidates(playUrl, [VideoCodec.Avc, VideoCodec.Hevc, VideoCodec.Av1]);
        Check(built.Select(c => c.Qn).SequenceEqual([VideoQuality.K4, VideoQuality.P1080F60, VideoQuality.P1080]) &&
              built[0] is { CodecId: VideoCodec.Avc, Mbps: > 15.19 and < 15.21 } && built[2] is { Pixels: 1920 * 1080, Fps: 30 },
            "candidates: one stream per automatic tier in the preferred codec, bitrate includes the audio, nominal picture when unstated");
        var avoiding = QualityLadder.Candidates(playUrl, [VideoCodec.Avc, VideoCodec.Hevc, VideoCodec.Av1], c => c is { Qn: VideoQuality.K4, CodecId: VideoCodec.Avc });
        Check(avoiding[0] is { Qn: VideoQuality.K4, CodecId: VideoCodec.Hevc }, "a codec the machine failed gives way to the next one of the tier");
        Check(QualityLadder.Candidates(playUrl, [VideoCodec.Avc], _ => true).Single().Qn == VideoQuality.P1080, "with everything avoided the lightest stream remains");
        var saving = QualityLadder.Candidates(playUrl, [VideoCodec.Avc, VideoCodec.Hevc, VideoCodec.Av1], c => !QualityLadder.SuitsPowerSaving(c));
        Check(saving.Select(c => c.Qn).SequenceEqual([VideoQuality.P1080]), "saving power: neither 4K nor 60 fps is chosen");
    }

    private static DashStream Video(int id, int codec, int width, int height, string frameRate, long bandwidth) => new()
    {
        Id = id,
        BaseUrl = $"https://{Cos}{VideoPath}{Query}",
        BackupUrls = [],
        CodecId = codec,
        Width = width,
        Height = height,
        FrameRate = frameRate,
        Bandwidth = bandwidth,
    };

    private static void Check(bool condition, string name)
    {
        if (!condition)
        {
            _failures++;
        }

        Console.WriteLine($"  [{(condition ? "ok" : "FAIL")}] {name}");
    }

    private static void UrlRules()
    {
        var source = $"https://{AliOv}{VideoPath}{Query}";
        Check(CdnUrl.TryReplaceHost(source, Hw, out var rewritten) && rewritten == $"https://{Hw}{VideoPath}{Query}",
            "host swap keeps path and signed query byte for byte");
        Check(CdnUrl.ReplaceHost($"http://{Cos}{VideoPath}{Query}", Hw).StartsWith($"https://{Hw}/", StringComparison.Ordinal),
            "host swap upgrades http to https");
        Check(CdnUrl.ReplaceHost(source, "UPOS-SZ-MIRRORHW.BILIVIDEO.COM.") == rewritten, "target host is normalised");

        var port = $"https://xy123x45x67x89xy.mcdn.bilivideo.cn:4483{VideoPath}{Query.Replace("os=aliovbv", "os=mcdn", StringComparison.Ordinal)}";
        Check(StreamHostExtractor.GetSwitchExclusion(new Uri(port)) == StreamSwitchExclusion.ExplicitPort && !CdnUrl.TryReplaceHost(port, Hw, out _),
            "URL with explicit port is excluded and never rewritten");
        var portOnMirror = $"https://{Cos}:8082{VideoPath}{Query}";
        Check(StreamHostExtractor.GetSwitchExclusion(new Uri(portOnMirror)) == StreamSwitchExclusion.ExplicitPort, "explicit port on a mirror host is excluded");
        var osMcdn = $"https://{Cos}{VideoPath}{Query.Replace("os=aliovbv", "os=mcdn", StringComparison.Ordinal)}";
        Check(StreamHostExtractor.GetSwitchExclusion(new Uri(osMcdn)) == StreamSwitchExclusion.Mcdn && !CdnUrl.TryReplaceHost(osMcdn, Hw, out _),
            "os=mcdn is excluded");
        Check(StreamHostExtractor.GetSwitchExclusion(new Uri($"https://cn-gdfs-ct-01-01.mcdn.bilivideo.com{VideoPath}{Query}")) == StreamSwitchExclusion.Mcdn,
            ".mcdn. host is excluded");
        Check(StreamHostExtractor.GetSwitchExclusion(new Uri($"https://upos-sz-302kodo.bilivideo.com{VideoPath}{Query}")) == StreamSwitchExclusion.Redirector302,
            "302 redirector is excluded");
        Check(StreamHostExtractor.GetSwitchExclusion(new Uri($"https://upos-sz-mirror14b.bilivideo.com{VideoPath}{Query}")) == StreamSwitchExclusion.Mirror14b,
            "upos-sz-mirror14b is excluded");
        Check(StreamHostExtractor.GetSwitchExclusion(new Uri($"https://{Akam}{VideoPath}{Query}")) == StreamSwitchExclusion.NotBilivideo &&
              !CdnUrl.TryReplaceHost($"https://{Akam}{VideoPath}{Query}", Hw, out _),
            "Akamai URL is not a host-swap source");
        Check(!CdnUrl.TryReplaceHost(source, Akam, out _) && !CdnUrl.TryReplaceHost(source, "evil.example.com", out _) &&
              !CdnUrl.TryReplaceHost(source, "upos-sz-mirror14b.bilivideo.com", out _),
            "only *.bilivideo.com mirrors are rewrite targets");
        Check(CdnUrl.NormalizeHost("upos-sz-mirrorcos.bilivideo.com:443") is null && CdnUrl.NormalizeHost("https://x.bilivideo.com") is null &&
              CdnUrl.NormalizeHost(" Upos-Sz-MirrorCos.Bilivideo.Com. ") == Cos,
            "host validation rejects ports/schemes and normalises case");
        Check(StreamHostExtractor.IsSwitchCandidate(new Uri(source)) && !StreamHostExtractor.IsSwitchCandidate(new Uri(port)),
            "IsSwitchCandidate unchanged for switchable and port URLs");

        var stream = Stream(VideoPath, $"https://{Akam}", $"https://{AliOv}", "https://xy123x45x67x89xy.mcdn.bilivideo.cn:4483");
        Check(CdnUrl.ResolveForHost(stream, Akam) == stream.BaseUrl, "issued host resolves to its own signed URL");
        Check(CdnUrl.ResolveForHost(stream, Hw) == $"https://{Hw}{VideoPath}{Query}", "other mirror resolves by swapping a switchable URL");
        Check(CdnUrl.ResolveForHost(stream, "xy123x45x67x89xy.mcdn.bilivideo.cn") is null, "MCDN host never resolves");
    }

    private static void SelectionPolicy()
    {
        static CdnBenchmarkResult R(string host, double mbps, CdnBenchmarkStage stage = CdnBenchmarkStage.Sustained, double ttfb = 50, bool ok = true) =>
            new() { Host = host, Mbps = mbps, Stage = stage, TtfbMs = ttfb, Ok = ok };

        Check(CdnSelection.ChooseAuto([R(Cos, 10), R(Hw, 11)], Cos, 0.15)?.Host == Cos, "hysteresis: +10% does not switch away from the previous host");
        Check(CdnSelection.ChooseAuto([R(Cos, 10), R(Hw, 11.6)], Cos, 0.15)?.Host == Hw, "hysteresis: +16% switches");
        Check(CdnSelection.ChooseAuto([R(Cos, 10, ok: false), R(Hw, 3)], Cos, 0.15)?.Host == Hw, "failed previous host does not hold");
        Check(CdnSelection.SelectBest([R(Cos, 50, CdnBenchmarkStage.Quick), R(Hw, 20)])?.Host == Hw, "stage 2 result outranks a faster stage 1 result");
        Check(CdnSelection.SelectBest([R(Cos, 20, ttfb: 90), R(Hw, 20, ttfb: 40)])?.Host == Hw, "equal Mbps: lower TTFB wins");
        Check(CdnSelection.SelectRecovery([R(Cos, 50), R(Hw, 40), R(Ali, 30)], Cos, [Hw])?.Host == Ali, "recovery skips current and stalled hosts");
        Check(string.Join(",", CdnSelection.RetainRecentStalledHosts(["a", "b", "a", "c", "d"], 3)) == "a,c,d", "recent stalled hosts are deduplicated and capped");

        var now = DateTimeOffset.UtcNow;
        var policy = CdnRefreshPolicy.Balanced;
        Check(CdnSelection.ClassifyAge(now.AddMinutes(-89), now, policy) == CdnResultAge.Fresh &&
              CdnSelection.ClassifyAge(now.AddMinutes(-91), now, policy) == CdnResultAge.Stale &&
              CdnSelection.ClassifyAge(now.AddMinutes(-121), now, policy) == CdnResultAge.Expired,
            "balanced profile: fresh < 90 min, stale < 2 h, then expired");

        var candidates = new List<CdnCandidate>
        {
            new(Cos, CdnCandidateSource.Builtin, StreamHostKind.Upos, true, null),
            new(AliOv, CdnCandidateSource.Playurl, StreamHostKind.Upos, true, null),
            new(Hw, CdnCandidateSource.Builtin, StreamHostKind.Upos, true, "disabled"),
            new(Ali, CdnCandidateSource.Learned, StreamHostKind.Upos, true, null),
        };
        var health = new Dictionary<string, CdnHostHealth>
        {
            [Cos] = new() { LastFailureAt = now.AddMinutes(-29) },
            [Hw] = new() { LastFailureAt = now.AddMinutes(-31) },
            [Ali] = new(),
        };
        var quarantined = CdnSelection.QuarantinedHosts(health, now, TimeSpan.FromMinutes(30));
        Check(quarantined.SetEquals([Cos]), "a playback failure quarantines the host for 30 minutes");
        Check(CdnSelection.SelectBest(CdnSelection.WithoutQuarantined([R(Cos, 50), R(Hw, 20)], quarantined))?.Host == Hw,
            "a quarantined host loses to a slower healthy one");
        Check(CdnSelection.SelectBest(CdnSelection.WithoutQuarantined([R(Cos, 50), R(Hw, 20, ok: false)], quarantined))?.Host == Cos,
            "a quarantined host is still used when nothing else is usable");
        Check(CdnSelection.SelectBest(CdnSelection.WithoutQuarantined([R(Cos, 50), R(Hw, 2)], quarantined, minimumMbps: 8))?.Host == Cos,
            "a quarantined host is still used when the others are slower than the video bitrate");
        Check(CdnSelection.QuarantinedHosts(health, now, TimeSpan.Zero).Count == 0, "zero quarantine disables the rule");

        // Failures of past sessions: beyond the quarantine they still weigh on the ranking, and fade.
        var halfLife = TimeSpan.FromDays(3);
        CdnHostHealth? stalling = null;
        for (var i = 0; i < 3; i++)
        {
            stalling = CdnSelection.ApplyPlaybackFailure(stalling, playbackStall: true, now.AddHours(-3 + i), halfLife);
        }
        var past = new Dictionary<string, CdnHostHealth> { [Cos] = stalling!, [Hw] = new() { PlaybackFailures = 1, LastFailureAt = now.AddHours(-1) } };
        var penalties = CdnSelection.StallPenalties(past, now, halfLife);
        Check(penalties.Count == 1 && penalties[Cos] is > 0.24 and < 0.27, $"three stalls quarter a host's ranking, one stall does not count ({penalties.GetValueOrDefault(Cos):0.00})");
        Check(CdnSelection.SelectBest([R(Cos, 50), R(Hw, 20)], penalties)?.Host == Hw && CdnSelection.SelectBest([R(Cos, 50), R(Hw, 10)], penalties)?.Host == Cos,
            "a host that kept stalling loses to a slower clean one, but not to one four times slower");
        Check(CdnSelection.ChooseAuto([R(Cos, 50), R(Hw, 20)], Hw, 0.15, penalties)?.Host == Hw, "hysteresis compares the penalised figures");
        Check(CdnSelection.SelectBest([R(Cos, 50), R(Hw, 25)], CdnSelection.StallPenalties(past, now.AddDays(1), halfLife))?.Host == Hw &&
              CdnSelection.SelectBest([R(Cos, 50), R(Hw, 25)], CdnSelection.StallPenalties(past, now.AddDays(4), halfLife))?.Host == Cos,
            "the penalty fades with a half-life of 3 days: a host twice as fast is back in front within 4 days");
        for (var i = 0; i < 20; i++)
        {
            stalling = CdnSelection.ApplyPlaybackFailure(stalling, playbackStall: true, now, halfLife);
        }
        Check(stalling!.StallScore == 8 && CdnSelection.StallPenalties(new Dictionary<string, CdnHostHealth> { [Cos] = stalling }, now.AddDays(10), halfLife).Count == 0,
            "the score is capped, so even a host that stalled all day is cleared after 10 days");
        var legacy = new Dictionary<string, CdnHostHealth> { [Cos] = new() { PlaybackFailures = 9, LastFailureAt = now.AddDays(-1) } };
        Check(CdnSelection.StallPenalties(legacy, now, halfLife)[Cos] is > 0.2 and < 0.25 && CdnSelection.StallPenalties(legacy, now.AddDays(12), halfLife).Count == 0,
            "stall counts stored before the score existed count as at most four, and fade the same way");
        Check(CdnSelection.StallPenalties(past, now, TimeSpan.Zero).Count == 0, "zero half-life disables the penalty");

        var window = CdnSelection.ChooseBenchmarkCandidates(candidates, Ali, 2).Select(c => c.Host).ToList();
        Check(window.SequenceEqual([Ali, AliOv]), "benchmark window: preferred host, then playurl, excluded hosts skipped, capped");
    }

    private static void StallDetector()
    {
        // 2 s samples: playback advances 2 s per sample while the buffer drains 1.5 s per sample.
        var draining = Enumerable.Range(0, 7)
            .Select(i => new PlaybackHealthSample(TimeSpan.FromSeconds(i * 2), 100 + i * 2, 13 - i * 1.5, Playing: true, Seeking: false))
            .ToList();
        Check(CdnStallDetector.ShouldPreemptivelyRecover(draining), "steadily draining low buffer triggers pre-emptive recovery");
        var healthy = draining.Select(s => s with { BufferedAhead = 30 }).ToList();
        Check(!CdnStallDetector.ShouldPreemptivelyRecover(healthy), "full buffer does not trigger");
        var seeking = draining.Select((s, i) => i == draining.Count - 1 ? s with { Seeking = true } : s).ToList();
        Check(!CdnStallDetector.ShouldPreemptivelyRecover(seeking), "seeking sample does not trigger");

        // A host delivering 85% of real time: the buffer loses 0.3 s per 2 s sample.
        var slow = Enumerable.Range(0, 31)
            .Select(i => new PlaybackHealthSample(TimeSpan.FromSeconds(i * 2), 100 + i * 2, 24 - i * 0.3, Playing: true, Seeking: false))
            .ToList();
        Check(CdnStallDetector.ShouldPreemptivelyRecover(slow), "slowly draining buffer below 20 s triggers pre-emptive recovery");
        Check(!CdnStallDetector.ShouldPreemptivelyRecover(slow.Take(15).ToList()), "slow drain needs a 40 s window");
        var roomy = slow.Select(s => s with { BufferedAhead = s.BufferedAhead + 10 }).ToList();
        Check(!CdnStallDetector.ShouldPreemptivelyRecover(roomy), "slow drain above 20 s of buffer does not trigger");
        var steady = slow.Select((s, i) => s with { BufferedAhead = 15 + (i % 2) * 0.4 }).ToList();
        Check(!CdnStallDetector.ShouldPreemptivelyRecover(steady), "steady low buffer does not trigger");

        TimeSpan[] waits = [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(95)];
        Check(CdnStallDetector.IsRebufferingRepeatedly(waits, TimeSpan.FromSeconds(96)), "three waits on an empty buffer within 90 s are a stall");
        Check(!CdnStallDetector.IsRebufferingRepeatedly(waits, TimeSpan.FromSeconds(120)), "waits older than 90 s do not count");
    }

    private static async Task SessionFlowsAsync()
    {
        var hosts = new Dictionary<string, (int, HttpStatusCode)>
        {
            [Cos] = (30, HttpStatusCode.PartialContent),
            [Akam] = (60, HttpStatusCode.PartialContent),
            [Hw] = (90, HttpStatusCode.PartialContent),
            [Ali] = (150, HttpStatusCode.PartialContent),
            [AliOv] = (250, HttpStatusCode.PartialContent),
            [CosOv] = (400, HttpStatusCode.PartialContent),
            [TfHw] = (2500, HttpStatusCode.PartialContent),
            [TfTx] = (40, HttpStatusCode.Forbidden),
        };
        var handler = new FakeCdnHandler(hosts);
        using var http = new HttpClient(handler);
        var time = new ShiftableTimeProvider();
        var store = new InMemoryCdnResultStore();
        var options = new CdnOptions { UserAgent = "TestAgent/1.0" };
        var optimizer = new CdnOptimizer(http, options, store, time);

        var video = Stream(VideoPath, $"https://{Akam}", $"https://{AliOv}", "https://xy123x45x67x89xy.mcdn.bilivideo.cn:4483");
        var audio = Stream(AudioPath, $"https://{Akam}", $"https://{AliOv}");

        using var cold = await optimizer.PrepareAsync(video, audio);
        Check(cold.Decision == CdnDecision.Probed && cold.Current.Host == Cos,
            $"cold start probes and picks the fastest host ({cold.Decision} -> {cold.Current.Host})");
        Check(cold.PrepareElapsed < TimeSpan.FromMilliseconds(800),
            $"cold start returns at the quorum, well inside the budget ({cold.PrepareElapsed.TotalMilliseconds:F0} ms)");
        Check(cold.VideoUrl == $"https://{Cos}{VideoPath}{Query}" && cold.AudioUrl == $"https://{Cos}{AudioPath}{Query}" && cold.Current.Rewritten,
            "video and audio are host-swapped from the switchable backup with the query intact");
        Check(cold.RefreshRecommended, "stage-1-only result recommends a background refresh");
        var probe = handler.Seen.First();
        Check(probe.Headers.UserAgent.ToString() == "TestAgent/1.0" && probe.Headers.Referrer?.ToString() == "https://www.bilibili.com/" &&
              probe.Headers.Range?.ToString() == "bytes=0-131071" && probe.Version == HttpVersion.Version11,
            "probe sends player UA, bilibili Referer, 128 KB Range over HTTP/1.1");
        Check(cold.Candidates.Any(c => c.Host == "xy123x45x67x89xy.mcdn.bilivideo.cn:4483" && c.ExcludedReason == "explicit port (PCDN)"),
            "port URL host is listed as excluded");

        await cold.StartupProbesCompletion;
        Check(cold.Results.Count == 8 && cold.Results.All(r => r.Host != "upos-sz-mirrorhwov.bilivideo.com"),
            $"benchmark window is capped at 8 hosts ({cold.Results.Count} probed)");
        var tx = cold.Results.FirstOrDefault(r => r.Host == TfTx);
        Check(tx is { Ok: false, Error: "HTTP 403" }, $"failing host is recorded with its reason ({tx?.Error})");
        Check(cold.Results.Any(r => r.Host == TfHw && r.Ok), "slow host finishes in the background after playback started");

        var before = handler.Requests;
        using (var cached = await optimizer.PrepareAsync(video, audio))
        {
            Check(cached.Decision == CdnDecision.CachedStale && cached.Current.Host == Cos && handler.Requests == before,
                $"next playback reuses the stage-1 result without any request ({cached.Decision}, {cached.PrepareElapsed.TotalMilliseconds:F1} ms)");
        }

        var refresh = await cold.RefreshAsync();
        Check(refresh.Results.Count(r => r.Stage == CdnBenchmarkStage.Sustained) == 3 && !refresh.Changed,
            "full benchmark measures the 3 finalists with 1 MB and leaves the current route alone");
        var sustainedProbe = handler.Seen.Last();
        Check(sustainedProbe.Headers.Range?.ToString() == "bytes=131072-1179647", "stage 2 reads 1 MB right after the stage 1 range");

        before = handler.Requests;
        using (var fresh = await optimizer.PrepareAsync(video, audio))
        {
            Check(fresh.Decision == CdnDecision.Cached && handler.Requests == before && !fresh.RefreshRecommended,
                $"fresh stage-2 result is used with no request ({fresh.PrepareElapsed.TotalMilliseconds:F1} ms)");
        }

        time.Offset = TimeSpan.FromMinutes(100);
        using (var stale = await optimizer.PrepareAsync(video, audio))
        {
            Check(stale.Decision == CdnDecision.CachedStale && stale.RefreshRecommended, "result past the soft TTL is used but flagged for refresh");
        }

        time.Offset = TimeSpan.FromMinutes(130);
        using (var expired = await optimizer.PrepareAsync(video, audio))
        {
            Check(expired.Decision == CdnDecision.Probed, "result past the hard TTL triggers a new probe");
        }

        time.Offset = TimeSpan.Zero;
        var first = cold.Current.Host;
        var stall1 = cold.ReportStall();
        Check(stall1.Action == CdnStallAction.Switched && stall1.Route!.Host != first && cold.Current.Host == stall1.Route.Host,
            $"stall rotates to the next measured host ({first} -> {stall1.Route?.Host})");
        var stall2 = cold.ReportStall();
        Check(stall2.Action == CdnStallAction.Cooldown && stall2.RetryAfter > TimeSpan.FromSeconds(6),
            $"second report inside 7 s is held back ({stall2.RetryAfter.TotalSeconds:F1} s)");

        var visited = new List<string> { first, stall1.Route!.Host };
        CdnStallDecision last = stall1;
        for (var i = 0; i < 12 && last.Action == CdnStallAction.Switched; i++)
        {
            time.Offset += TimeSpan.FromSeconds(16);
            last = cold.ReportStall();
            if (last.Action == CdnStallAction.Switched && last.Route is { } route)
            {
                visited.Add(route.Host);
            }
        }

        Check(last.Action == CdnStallAction.NoAlternative && last.RetryBenchmark && cold.Current.Host == visited[^1] && visited.Distinct().Count() == visited.Count,
            $"after every measured host stalled once, playback stays put instead of returning to the stalled origin ({string.Join(" > ", visited)})");
        var recovery = await cold.RefreshAsync(recovery: true);
        Check(recovery.Changed && cold.Current.Host == recovery.Recommended.Host && cold.Current.Host != visited[^1],
            $"recovery benchmark moves playback to a host that did not stall recently ({recovery.Recommended.Host})");

        using var walk = await optimizer.PrepareAsync(video, audio);
        var fallbackHosts = walk.FallbackHosts;
        Check(fallbackHosts.Contains(Akam) && fallbackHosts.Distinct().Count() == fallbackHosts.Count, $"fallback order: {string.Join(" > ", fallbackHosts)}");
        var tried = new List<string> { walk.Current.Host };
        while (walk.NextHost() is { } next)
        {
            tried.Add(next.Host);
        }

        Check(tried.Distinct().Count() == tried.Count && tried.Contains(Akam), $"NextHost walks every route once, then returns null ({tried.Count} routes)");

        before = handler.Requests;
        optimizer.Options = options with { Mode = CdnMode.Pinned, PinnedHost = Hw };
        using (var pinned = await optimizer.PrepareAsync(video, audio))
        {
            Check(pinned.Decision == CdnDecision.Pinned && pinned.VideoUrl == $"https://{Hw}{VideoPath}{Query}" && handler.Requests == before,
                "pinned host is applied immediately without probing");
            Check(pinned.ReportStall().Action == CdnStallAction.Inactive, "pinned mode does not auto-rotate on stalls");
        }

        optimizer.Options = options with { Mode = CdnMode.Pinned, PinnedHost = "evil.example.com" };
        using (var invalid = await optimizer.PrepareAsync(video, audio))
        {
            Check(invalid.Decision == CdnDecision.Origin && invalid.Current.IsOrigin, "invalid pinned host falls back to the issued URLs");
        }

        optimizer.Options = options with { Mode = CdnMode.Off };
        using (var off = await optimizer.PrepareAsync(video, audio))
        {
            Check(off.Decision == CdnDecision.Off && off.VideoUrl == video.BaseUrl && off.AudioUrl == audio.BaseUrl, "off mode returns the issued URLs");
        }

        var disabledOptimizer = new CdnOptimizer(http, options with { DisabledHosts = [Cos] }, new InMemoryCdnResultStore(), time);
        using (var disabled = await disabledOptimizer.PrepareAsync(video, audio))
        {
            Check(disabled.Current.Host != Cos && disabled.Candidates.Any(c => c.Host == Cos && c.ExcludedReason == "disabled"),
                $"disabled host is never chosen ({disabled.Current.Host})");
        }

        var lazyOptimizer = new CdnOptimizer(http, options with { StartupProbeBudget = TimeSpan.Zero }, new InMemoryCdnResultStore(), time);
        using (var lazy = await lazyOptimizer.PrepareAsync(video, audio))
        {
            Check(lazy.Decision == CdnDecision.Origin && lazy.PrepareElapsed < TimeSpan.FromMilliseconds(50),
                $"zero budget starts on the issued URLs at once ({lazy.PrepareElapsed.TotalMilliseconds:F1} ms)");
            await lazy.StartupProbesCompletion;
            Check(await lazyOptimizer.GetAutoBestAsync() is null && lazy.Results.Count > 0, "background probes still feed the session results");
        }

        var path = Path.Combine(Path.GetTempPath(), $"bilinative-cdn-{Guid.NewGuid():N}.json");
        try
        {
            var fileStore = new JsonFileCdnResultStore(path);
            var persisted = new CdnOptimizer(http, options, fileStore, time);
            using (await persisted.PrepareAsync(video, audio))
            {
            }

            await persisted.FlushAsync();
            var reloaded = await fileStore.LoadAsync();
            var json = await File.ReadAllTextAsync(path);
            Check(reloaded?.AutoBest?.Host == Cos && reloaded.Hosts.Count > 0 && !json.Contains("upsig", StringComparison.Ordinal),
                $"JSON store round-trips the result and holds host names only ({reloaded?.Hosts.Count} hosts)");
            await File.WriteAllTextAsync(path, "{ not json");
            Check(await fileStore.LoadAsync() is null, "corrupt JSON file loads as empty");
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// An 8 Mbps video: a host that stalled playback is not chosen again while it is quarantined, and a stall never
    /// moves playback to a host measured slower than the video.
    /// </summary>
    private static async Task FailingHostsAsync()
    {
        var hosts = new Dictionary<string, (int, HttpStatusCode)>
        {
            [Cos] = (30, HttpStatusCode.PartialContent),
            [Akam] = (60, HttpStatusCode.PartialContent),
            [Hw] = (90, HttpStatusCode.PartialContent),
            [Ali] = (150, HttpStatusCode.PartialContent),
            [AliOv] = (250, HttpStatusCode.PartialContent),
            [CosOv] = (400, HttpStatusCode.PartialContent),
        };
        using var http = new HttpClient(new FakeCdnHandler(hosts));
        var time = new ShiftableTimeProvider();
        var options = new CdnOptions { UserAgent = "TestAgent/1.0", BuiltinHosts = [new(Cos, "COS"), new(Hw, "HW"), new(Ali, "ALI"), new(CosOv, "COSOV")] };
        var optimizer = new CdnOptimizer(http, options, new InMemoryCdnResultStore(), time);
        var video = Stream(VideoPath, $"https://{Akam}", $"https://{AliOv}") with { Bandwidth = 8_000_000 };

        using var first = await optimizer.PrepareAsync(video, null);
        await first.StartupProbesCompletion;
        Check(first.Current.Host == Cos, $"the fastest host is chosen first ({first.Current.Host})");
        var visited = new List<string> { first.Current.Host };
        CdnStallDecision last;
        do
        {
            time.Offset += TimeSpan.FromSeconds(16);
            last = first.ReportStall();
            if (last.Route is { } route)
            {
                visited.Add(route.Host);
            }
        }
        while (last.Action == CdnStallAction.Switched && visited.Count < 10);

        Check(visited.SequenceEqual([Cos, Akam, Hw]) && last.Action == CdnStallAction.NoAlternative,
            $"a stall never moves to a host measured below the video bitrate ({string.Join(" > ", visited)}, then {last.Action})");

        // A new playback after Cos alone has failed recently.
        var fresh = new CdnOptimizer(http, options, new InMemoryCdnResultStore(), time);
        using (var stalling = await fresh.PrepareAsync(video, null))
        {
            await stalling.StartupProbesCompletion;
            stalling.ReportStall();
        }

        using var next = await fresh.PrepareAsync(video, null);
        await next.StartupProbesCompletion;
        Check(next.Current.Host == Akam, $"the next playback avoids the host that just stalled ({next.Current.Host})");
        var refresh = await next.RefreshAsync();
        Check(refresh.Recommended.Host == Akam, $"the benchmark does not return to the quarantined host ({refresh.Recommended.Host})");

        time.Offset += TimeSpan.FromMinutes(31);
        var later = await next.RefreshAsync();
        Check(later.Recommended.Host == Cos, $"the quarantine ends after 30 minutes ({later.Recommended.Host})");

        // A restart after Cos stalled three times two hours ago: the quarantine is over, the stored history is not.
        var history = new CdnStoreState
        {
            Hosts = new Dictionary<string, CdnHostHealth>
            {
                [Cos] = new() { PlaybackFailures = 3, StallScore = 3, LastFailureAt = time.GetUtcNow().AddHours(-2), LastSeenAt = time.GetUtcNow() },
            },
        };
        var restarted = new CdnOptimizer(http, options, new InMemoryCdnResultStore(history), time);
        using var afterRestart = await restarted.PrepareAsync(video, null);
        await afterRestart.StartupProbesCompletion;
        Check(afterRestart.Current.Host == Akam, $"a host that kept stalling in an earlier session is not picked first after a restart ({afterRestart.Current.Host})");
        using var kept = await restarted.PrepareAsync(video, null, keepHost: Hw);
        Check(kept.Decision == CdnDecision.Kept && kept.Current.Host == Hw, "a change of streams keeps the node the playback is on");
    }

    private static DashStream Stream(string path, params string[] origins) => new()
    {
        Id = 80,
        BaseUrl = origins[0] + path + Query.Replace("os=aliovbv", origins[0].Contains("akamaized", StringComparison.Ordinal) ? "os=akam" : "os=aliovbv", StringComparison.Ordinal),
        BackupUrls = origins.Skip(1)
            .Select(o => o + path + (o.Contains(".mcdn.", StringComparison.Ordinal) ? Query.Replace("os=aliovbv", "os=mcdn", StringComparison.Ordinal) : Query))
            .ToList(),
    };
}
