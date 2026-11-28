using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using BiliNative.Network;
using BiliNative.Network.Models;
using BiliNative.Network.Session;

namespace BiliNative.Media.Smoke;

/// <summary>
/// Measures what a change of video stream looks and sounds like in libmpv, without a window or an audio device.
/// The test streams carry their frame number in the picture (16 black or white blocks along the bottom, least
/// significant bit on the left), so every rendered frame says which source frame it is: the time each one was
/// shown, read against the audio clock, gives the freeze, the repeated and the skipped frames of a switch.
/// Usage: BiliNative.Media.Smoke switch-probe --media &lt;folder&gt; [--mode &lt;mode&gt;] [--from v360.m4s]
/// [--to v1080.m4s] [--audio a.m4s] [--fps 30] [--latency 150] [--kbps 0] [--hwdec no] [--speed 1] [--at 6]
/// [--length &lt;seconds&gt;] [--paused] [--set name=value,…] [--bili &lt;bvid&gt;] [--log]
/// The folder is served over a loopback HTTP server that answers ranged requests after <c>--latency</c>
/// milliseconds (a stand-in for the connection set-up of a CDN node) and at most <c>--kbps</c> kilobits a second;
/// <c>--bili</c> takes the streams of a public video as an anonymous client gets them instead.
/// Modes: <c>reload</c> opens the other stream at the position (what a switch used to be); <c>track</c> adds it
/// with <c>video-add</c> and selects it; <c>edl</c> has both streams as tracks of one file and selects the other;
/// <c>bridge</c> and <c>edlbridge</c> do the same under a second instance released in step with the first;
/// <c>player</c> runs the switch through the app's own classes (see <see cref="PlayerSwitchProbe"/>).
/// The test streams are two encodes of one clip as video-only fragmented MP4 plus an audio file, e.g.
/// <c>ffmpeg -f lavfi -i "color=gray:s=320x180:r=30:d=90,format=gray,geq=lum='if(gte(Y,120),255*mod(floor(N/pow(2,floor(X/20))),2),128)'"</c>
/// scaled with <c>flags=neighbor</c> and written with <c>-movflags +frag_keyframe+empty_moov+default_base_moof+global_sidx</c>.
/// </summary>
internal static unsafe partial class QualitySwitchProbe
{
    private const string Lib = "libmpv-2.dll";
    private const int Width = 320;
    private const int Height = 180;
    private const int Stride = Width * 4;

    /// <summary>HTTP identity for streams that are not served by the loopback server.</summary>
    private static (string, string)[] s_headers = [];

    public static int Run(string[] args)
    {
        string Arg(string name, string fallback)
        {
            var i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
        }
        double Number(string name, double fallback) => double.Parse(Arg(name, fallback.ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);

        var media = Path.GetFullPath(Arg("--media", "."));
        var mode = Arg("--mode", "bridge");
        var fps = Number("--fps", 30);
        var speed = Number("--speed", 1);
        var at = Number("--at", 6);
        var hwdec = Arg("--hwdec", "no");
        var verbose = args.Contains("--log");

        using var server = new RangeServer(media, (int)Number("--latency", 150), (int)Number("--kbps", 0));
        var from = server.Url(Arg("--from", "v360.m4s"));
        var to = server.Url(Arg("--to", "v1080.m4s"));
        var audio = server.Url(Arg("--audio", "a.m4s"));
        var mediaLength = Number("--length", 90.067);
        if (Arg("--bili", string.Empty) is { Length: > 0 } bvid)
        {
            // Streams of a public video as an anonymous client gets them: the lowest and the highest AVC tier.
            using var client = new BiliClient(new BiliClientOptions(), new InMemoryDeviceIdentityStore());
            var detail = client.Video.GetDetailAsync(bvid).GetAwaiter().GetResult();
            var play = client.Player.GetPlayUrlAsync(new PlayUrlRequest { Bvid = bvid, Cid = detail.Cid, Quality = VideoQuality.P480, TryLook = true }).GetAwaiter().GetResult();
            var avc = play.Videos.Where(v => v.CodecId == VideoCodec.Avc).OrderBy(v => v.Bandwidth).ToList();
            from = avc[0].BaseUrl;
            to = avc[^1].BaseUrl;
            audio = play.Audios.MaxBy(a => a.Bandwidth)!.BaseUrl;
            mediaLength = play.TimeLengthMilliseconds / 1000.0;
            s_headers = [("user-agent", client.Options.UserAgent), ("referrer", "https://www.bilibili.com/")];
            Console.WriteLine($"== switch-probe mode={mode} {bvid} qn {avc[0].Id} {avc[0].Width}x{avc[0].Height} -> qn {avc[^1].Id} {avc[^1].Width}x{avc[^1].Height} speed={speed} hwdec={hwdec} (picture figures do not apply: no frame numbers in the picture)");
        }
        else
        {
            Console.WriteLine($"== switch-probe mode={mode} {Path.GetFileName(from)} -> {Path.GetFileName(to)} fps={fps} speed={speed} latency={server.LatencyMs} ms hwdec={hwdec}");
        }

        if (mode == "player")
        {
            return PlayerSwitchProbe.Run(from, to, audio, mediaLength, at, speed, args.Contains("--paused"), s_headers,
                [.. Arg("--set", string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(o => new KeyValuePair<string, string>(o.Split('=')[0], o.Split('=')[1]))]);
        }

        using var main = new Instance("A", hwdec, withAudio: true);
        var edl = mode.StartsWith("edl", StringComparison.Ordinal);
        if (edl)
        {
            // Every quality is a track of one timeline; a track is only opened once it is selected.
            var length = Arg("--length", string.Empty) is { Length: > 0 } seconds ? ",length=" + seconds : string.Empty;
            string Part(string url, string title) =>
                $"!new_stream;!no_clip;!no_chapters;!delay_open,media_type=video,codec=h264;!track_meta,title={title};%{Encoding.UTF8.GetByteCount(url)}%{url}{length}";
            main.Command("loadfile", "edl://" + Part(from, "from") + ";" + Part(to, "to"), "replace", "-1", $"audio-file={Escape(audio)},pause=no,vid=1");
        }
        else
        {
            main.Command("loadfile", from, "replace", "-1", $"audio-file={Escape(audio)},pause=no");
        }
        main.WaitEvent(EventPlaybackRestart, 20);
        Console.WriteLine(FormattableString.Invariant($"  loaded: duration={main.GetDouble("duration"):0.0} seekable={main.GetString("seekable")} partially-seekable={main.GetString("partially-seekable")} fps={main.GetDouble("container-fps"):0.##}"));
        if (speed != 1)
        {
            main.Set("speed", speed.ToString(CultureInfo.InvariantCulture));
        }
        Thread.Sleep(TimeSpan.FromSeconds(at));

        var clock = new AudioClockSampler(main);
        clock.Start();
        Thread.Sleep(500);
        var requested = Stopwatch.GetTimestamp();
        long shown = 0, hidden = 0;
        Instance? bridge = null;
        try
        {
            switch (mode)
            {
                case "reload":
                    var position = main.GetDouble("time-pos");
                    main.Command("loadfile", to, "replace", "-1", FormattableString.Invariant($"audio-file={Escape(audio)},start={position:0.###},pause=no"));
                    break;
                case "track":
                    AddAndSelect(main, to, requested);
                    break;
                case "edl":
                    if (args.Contains("--paused"))
                    {
                        main.Set("pause", "yes");
                        Thread.Sleep(300);
                        Console.WriteLine($"  paused on frame {main.Frames[^1].Code}");
                        requested = Stopwatch.GetTimestamp();
                    }
                    main.Mark("set vid");
                    main.Set("vid", "2");
                    break;
                case "bridge":
                case "edlbridge":
                    bridge = new Instance("B", hwdec, withAudio: false);
                    (shown, hidden) = RunBridge(main, bridge, to, fps, speed, requested, edl);
                    break;
                default:
                    Console.WriteLine("unknown mode");
                    return 2;
            }
            Thread.Sleep(4000);
            if (args.Contains("--paused"))
            {
                var last = main.Frames[^1];
                Console.WriteLine($"  still paused: frame {last.Code}, rendered {Stopwatch.GetElapsedTime(requested, last.At).TotalMilliseconds:0} ms after the switch");
                main.Command("seek", "20", "absolute+exact");
                Thread.Sleep(1500);
                Console.WriteLine($"  after seek to 20 s while paused: frame {main.Frames[^1].Code}");
            }
            Console.WriteLine(FormattableString.Invariant(
                $"  after: vid={main.GetString("vid")} time-pos={main.GetDouble("time-pos"):0.00} demuxer-cache-time={main.GetDouble("demuxer-cache-time"):0.00} cache-speed={main.GetDouble("cache-speed"):0} idle={main.GetString("demuxer-cache-idle")} duration={main.GetDouble("duration"):0.0} w={main.GetString("video-params/w")} eof={main.GetString("eof-reached")} tracks={main.GetLong("track-list/count")}"));
        }
        finally
        {
            clock.Stop();
        }

        Report(main, bridge, clock, fps, speed, requested, shown, hidden, verbose);
        bridge?.Dispose();
        return 0;
    }

    /// <summary>Opens <paramref name="url"/> as a second video track while the first keeps playing, then selects it.</summary>
    private static void AddAndSelect(Instance main, string url, long requested)
    {
        main.Command("video-add", url, "auto");
        Console.WriteLine($"  video-add returned after {Ms(requested):0} ms");
        var count = main.GetLong("track-list/count");
        string? id = null;
        for (var i = 0; i < count; i++)
        {
            if (main.GetString($"track-list/{i}/type") == "video" && main.GetString($"track-list/{i}/external") == "yes")
            {
                id = main.GetString($"track-list/{i}/id");
            }
        }
        main.Mark("set vid");
        main.Set("vid", id ?? "2");
    }

    /// <summary>
    /// The bridge: a second, video-only instance is parked on the frame the first one will reach shortly and is
    /// released at that moment, so both show the same frames. While it covers the picture the first instance
    /// changes its video track; once that one shows frames again the cover is taken away.
    /// </summary>
    private static (long Shown, long Hidden) RunBridge(Instance main, Instance bridge, string url, double fps, double speed, long requested, bool edl)
    {
        // The first instance opens the new stream in the background while the old one plays on.
        var add = edl ? Task.CompletedTask : Task.Run(() => main.Command("video-add", url, "auto"));

        var lead = 2.5 * speed;
        double target = 0;
        for (var attempt = 1; ; attempt++)
        {
            target = Math.Round((main.GetDouble("audio-pts") + lead) * fps) / fps;
            var options = FormattableString.Invariant($"start={target:0.######},pause=yes,aid=no,hr-seek=yes");
            if (attempt == 1)
            {
                bridge.Command("loadfile", url, "replace", "-1", options);
            }
            else
            {
                bridge.Command("seek", target.ToString("0.######", CultureInfo.InvariantCulture), "absolute+exact");
            }
            bridge.WaitEvent(EventPlaybackRestart, 20);
            var parked = bridge.GetDouble("time-pos");
            var now = main.GetDouble("audio-pts");
            Console.WriteLine(FormattableString.Invariant($"  bridge parked at {parked:0.000}s (asked {target:0.000}s) after {Ms(requested):0} ms; main at {now:0.000}s"));
            target = parked;
            if (now < parked - 0.15 * speed)
            {
                break;
            }
            lead *= 1.6;
        }
        if (speed != 1)
        {
            bridge.Set("speed", speed.ToString(CultureInfo.InvariantCulture));
        }

        // Release the bridge when the audio clock of the main instance reaches the parked frame.
        var (sampleAt, samplePts) = main.SampleAudioClock();
        var due = sampleAt + (long)((target - samplePts) / speed * Stopwatch.Frequency);
        SpinUntil(due);
        bridge.Set("pause", "no");
        var shown = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 10;
        Console.WriteLine($"  bridge released after {Ms(requested):0} ms");

        add.Wait();
        SpinUntil(shown);
        var count = edl ? 0 : main.GetLong("track-list/count");
        string id = "2";
        for (var i = 0; i < count; i++)
        {
            if (main.GetString($"track-list/{i}/type") == "video" && main.GetString($"track-list/{i}/external") == "yes")
            {
                id = main.GetString($"track-list/{i}/id") ?? id;
            }
        }
        main.Mark("set vid");
        var switchAt = Stopwatch.GetTimestamp();
        main.Set("vid", id);

        // Frames of the new track flowing again: a handful rendered after the switch.
        var deadline = Stopwatch.GetTimestamp() + 10 * Stopwatch.Frequency;
        while (main.FramesSince(switchAt + Stopwatch.Frequency / 50) < 6 && Stopwatch.GetTimestamp() < deadline)
        {
            Thread.Sleep(5);
        }
        var hidden = Stopwatch.GetTimestamp();
        Console.WriteLine($"  main back after {Stopwatch.GetElapsedTime(switchAt).TotalMilliseconds:0} ms; bridge hidden after {Ms(requested):0} ms");
        return (shown, hidden);
    }

    /// <summary>A value of an mpv key=value list, with its length so that commas and equals signs are taken verbatim.</summary>
    private static string Escape(string value) => $"%{Encoding.UTF8.GetByteCount(value)}%{value}";

    private static double Ms(long since) => Stopwatch.GetElapsedTime(since).TotalMilliseconds;

    private static void SpinUntil(long timestamp)
    {
        while (true)
        {
            var left = timestamp - Stopwatch.GetTimestamp();
            if (left <= 0)
            {
                return;
            }
            if (left > Stopwatch.Frequency / 200)
            {
                Thread.Sleep(1);
            }
            else
            {
                Thread.SpinWait(50);
            }
        }
    }

    private static void Report(Instance main, Instance? bridge, AudioClockSampler clock, double fps, double speed, long requested, long shown, long hidden, bool verbose)
    {
        // What the viewer sees: the main instance, except while the bridge covers it.
        var frames = new List<(long At, int Code, char Who)>();
        foreach (var f in main.Frames)
        {
            if (bridge is null || f.At < shown || f.At >= hidden)
            {
                frames.Add((f.At, f.Code, 'A'));
            }
        }
        if (bridge is not null)
        {
            foreach (var f in bridge.Frames)
            {
                if (f.At >= shown && f.At < hidden)
                {
                    frames.Add((f.At, f.Code, 'B'));
                }
            }
            // The frame each layer was showing when the cover changed hands.
            int At(Instance i, long t) => i.Frames.LastOrDefault(f => f.At <= t).Code;
            Console.WriteLine($"  cover on : main shows frame {At(main, shown)}, bridge shows frame {At(bridge, shown)}");
            Console.WriteLine($"  cover off: bridge shows frame {At(bridge, hidden)}, main shows frame {At(main, hidden)}");
        }
        frames.Sort((a, b) => a.At.CompareTo(b.At));

        var window = frames.Where(f => f.At >= requested - Stopwatch.Frequency).ToList();
        double maxGap = 0, gapAt = 0;
        int repeated = 0, skipped = 0, backwards = 0;
        var previous = window[0];
        var frameMs = 1000 / fps / speed;
        foreach (var f in window.Skip(1))
        {
            var step = f.Code - previous.Code;
            if (step == 0)
            {
                continue;
            }
            var gap = Stopwatch.GetElapsedTime(previous.At, f.At).TotalMilliseconds;
            if (gap > maxGap)
            {
                maxGap = gap;
                gapAt = Stopwatch.GetElapsedTime(requested, previous.At).TotalMilliseconds;
            }
            if (step < 0)
            {
                backwards++;
            }
            else if (step > 1)
            {
                skipped += step - 1;
            }
            if (gap > frameMs * 1.6)
            {
                repeated += (int)Math.Round(gap / frameMs) - 1;
            }
            previous = f;
        }
        Console.WriteLine(FormattableString.Invariant(
            $"  picture: longest still {maxGap:0} ms (frame time {frameMs:0.0} ms) at {gapAt:0} ms after the request; frame slots repeated {repeated}, source frames skipped {skipped}, backwards {backwards}"));

        // Picture against sound: the frame on screen versus the frame the audio clock calls for.
        double worst = 0;
        foreach (var f in window)
        {
            if (clock.PtsAt(f.At) is { } pts)
            {
                var error = (f.Code / fps - pts) * 1000;
                if (Math.Abs(error) > Math.Abs(worst))
                {
                    worst = error;
                }
            }
        }
        Console.WriteLine(FormattableString.Invariant($"  picture vs audio clock: worst offset {worst:0} ms"));
        Console.WriteLine(FormattableString.Invariant(
            $"  audio clock: {clock.Count} samples, largest step against wall time {clock.WorstStepMs(speed):0.0} ms, stalls over 30 ms: {clock.Stalls(speed)}"));
        foreach (var line in main.Notes.Concat(bridge?.Notes ?? []).OrderBy(n => n.At))
        {
            if (verbose || line.Important)
            {
                Console.WriteLine(FormattableString.Invariant($"    {Stopwatch.GetElapsedTime(requested, line.At).TotalMilliseconds,7:0} ms {line.Text}"));
            }
        }
        if (verbose)
        {
            foreach (var f in window)
            {
                Console.WriteLine(FormattableString.Invariant($"    f {Stopwatch.GetElapsedTime(requested, f.At).TotalMilliseconds,7:0.0} ms {f.Who} {f.Code}"));
            }
        }
    }

    /// <summary>Reads <c>audio-pts</c> of an instance every few milliseconds against the wall clock.</summary>
    private sealed class AudioClockSampler(Instance instance)
    {
        private readonly List<(long At, double Pts)> _samples = [];
        private Thread? _thread;
        private volatile bool _stop;

        public int Count => _samples.Count;

        public void Start()
        {
            _thread = new Thread(() =>
            {
                while (!_stop)
                {
                    var before = Stopwatch.GetTimestamp();
                    var (at, pts) = instance.SampleAudioClock();
                    if (!double.IsNaN(pts) && Stopwatch.GetElapsedTime(before).TotalMilliseconds < 2)
                    {
                        _samples.Add((at, pts));
                    }
                    Thread.Sleep(4);
                }
            }) { IsBackground = true };
            _thread.Start();
        }

        public void Stop()
        {
            _stop = true;
            _thread?.Join();
        }

        public double? PtsAt(long at)
        {
            for (var i = _samples.Count - 1; i > 0; i--)
            {
                if (_samples[i - 1].At <= at && at <= _samples[i].At)
                {
                    var (a, b) = (_samples[i - 1], _samples[i]);
                    return a.Pts + (b.Pts - a.Pts) * (at - a.At) / Math.Max(1, b.At - a.At);
                }
            }
            return null;
        }

        /// <summary>The largest disagreement between two consecutive samples and the wall time between them.</summary>
        public double WorstStepMs(double speed)
        {
            double worst = 0;
            for (var i = 1; i < _samples.Count; i++)
            {
                var wall = Stopwatch.GetElapsedTime(_samples[i - 1].At, _samples[i].At).TotalMilliseconds;
                var media = (_samples[i].Pts - _samples[i - 1].Pts) * 1000 / speed;
                if (Math.Abs(media - wall) > Math.Abs(worst))
                {
                    worst = media - wall;
                }
            }
            return worst;
        }

        public int Stalls(double speed)
        {
            var stalls = 0;
            for (var i = 1; i < _samples.Count; i++)
            {
                var wall = Stopwatch.GetElapsedTime(_samples[i - 1].At, _samples[i].At).TotalMilliseconds;
                var media = (_samples[i].Pts - _samples[i - 1].Pts) * 1000 / speed;
                if (Math.Abs(media - wall) > 30)
                {
                    stalls++;
                }
            }
            return stalls;
        }
    }

    /// <summary>One libmpv instance rendered in software into memory, with every frame and event time-stamped.</summary>
    private sealed class Instance : IDisposable
    {
        private readonly nint _ctx;
        private readonly nint _render;
        private readonly Thread _renderThread;
        private readonly Thread _eventThread;
        private readonly AutoResetEvent _wake = new(false);
        private readonly byte* _pixels = (byte*)NativeMemory.AllocZeroed(Stride * Height);
        private readonly List<(long At, int Code)> _frames = [];
        private readonly List<(long At, string Text, bool Important)> _notes = [];
        private readonly Lock _gate = new();
        private readonly string _name;
        private GCHandle _self;
        private volatile bool _disposing;
        private int _lastEvent;
        private long _eventSerial;

        public Instance(string name, string hwdec, bool withAudio)
        {
            _name = name;
            _ctx = Create();
            foreach (var (key, value) in new (string, string)[]
            {
                ("vo", "libmpv"), ("ao", "null"), ("config", "no"), ("terminal", "no"), ("load-scripts", "no"), ("ytdl", "no"),
                ("osd-level", "0"), ("idle", "yes"), ("keep-open", "yes"), ("audio-file-auto", "no"), ("sub-auto", "no"),
                ("hwdec", hwdec), ("framedrop", "no"), ("cache", "yes"), ("demuxer-max-bytes", "256MiB"),
                ("demuxer-readahead-secs", "60"), ("cache-pause-wait", "1"), ("network-timeout", "15"),
                ("aid", withAudio ? "auto" : "no"),
            })
            {
                Check(SetOptionString(_ctx, key, value), key);
            }
            foreach (var (key, value) in s_headers)
            {
                Check(SetOptionString(_ctx, key, value), key);
            }
            Check(Initialize(_ctx), "mpv_initialize");
            RequestLogMessages(_ctx, "v");

            _self = GCHandle.Alloc(this);
            nint render;
            fixed (byte* api = "sw\0"u8)
            {
                var parameters = stackalloc RenderParam[2];
                parameters[0] = new RenderParam { Type = 1, Data = api };
                parameters[1] = default;
                Check(RenderContextCreate(&render, _ctx, parameters), "mpv_render_context_create");
            }
            _render = render;
            RenderContextSetUpdateCallback(_render, &OnUpdate, GCHandle.ToIntPtr(_self));
            _renderThread = new Thread(RenderLoop) { IsBackground = true };
            _renderThread.Start();
            _eventThread = new Thread(EventLoop) { IsBackground = true };
            _eventThread.Start();
            foreach (var property in new[] { "video-out-params/w", "current-tracks/video/id", "paused-for-cache", "seeking", "avsync", "vo-configured", "video-params/w", "estimated-vf-fps", "video-frame-info/picture-type", "time-pos", "video-codec", "current-tracks/video/codec" })
            {
                ObserveProperty(_ctx, 1, property, 1);
            }
        }

        public List<(long At, int Code)> Frames
        {
            get
            {
                lock (_gate)
                {
                    return [.. _frames];
                }
            }
        }

        public List<(long At, string Text, bool Important)> Notes
        {
            get
            {
                lock (_gate)
                {
                    return [.. _notes];
                }
            }
        }

        public int FrameCount
        {
            get
            {
                lock (_gate)
                {
                    return _frames.Count;
                }
            }
        }

        /// <summary>Distinct frames rendered since <paramref name="timestamp"/>.</summary>
        public int FramesSince(long timestamp)
        {
            lock (_gate)
            {
                var count = 0;
                for (var i = _frames.Count - 1; i > 0 && _frames[i].At >= timestamp; i--)
                {
                    if (_frames[i].Code != _frames[i - 1].Code)
                    {
                        count++;
                    }
                }
                return count;
            }
        }

        public void Mark(string text)
        {
            lock (_gate)
            {
                _notes.Add((Stopwatch.GetTimestamp(), $"{_name} -- {text}", true));
            }
        }

        public void Command(params string[] args)
        {
            var pointers = stackalloc nint[args.Length + 1];
            for (var i = 0; i < args.Length; i++)
            {
                pointers[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
            }
            pointers[args.Length] = 0;
            var status = QualitySwitchProbe.Command(_ctx, pointers);
            for (var i = 0; i < args.Length; i++)
            {
                Marshal.FreeCoTaskMem(pointers[i]);
            }
            Check(status, args[0]);
        }

        public void Set(string name, string value) => Check(SetPropertyString(_ctx, name, value), name);

        public double GetDouble(string name)
        {
            var value = double.NaN;
            GetProperty(_ctx, name, 5, &value);
            return value;
        }

        public long GetLong(string name)
        {
            long value = 0;
            GetProperty(_ctx, name, 4, &value);
            return value;
        }

        public string? GetString(string name)
        {
            var pointer = GetPropertyString(_ctx, name);
            if (pointer == 0)
            {
                return null;
            }
            var text = Marshal.PtrToStringUTF8(pointer);
            Free(pointer);
            return text;
        }

        /// <summary><c>audio-pts</c> with the time it was read at (the middle of the call).</summary>
        public (long At, double Pts) SampleAudioClock()
        {
            var before = Stopwatch.GetTimestamp();
            var pts = GetDouble("audio-pts");
            var after = Stopwatch.GetTimestamp();
            return (before + (after - before) / 2, pts);
        }

        public bool WaitEvent(int eventId, double seconds)
        {
            var serial = Interlocked.Read(ref _eventSerial);
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed.TotalSeconds < seconds)
            {
                lock (_gate)
                {
                    if (_eventSerial != serial && _lastEvent == eventId)
                    {
                        return true;
                    }
                }
                Thread.Sleep(2);
            }
            return false;
        }

        public void Dispose()
        {
            _disposing = true;
            _wake.Set();
            _renderThread.Join();
            RenderContextFree(_render);
            TerminateDestroy(_ctx);
            _eventThread.Join(2000);
            _self.Free();
            NativeMemory.Free(_pixels);
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static void OnUpdate(nint context) => ((Instance)GCHandle.FromIntPtr(context).Target!)._wake.Set();

        private void RenderLoop()
        {
            var size = stackalloc int[2] { Width, Height };
            nuint stride = Stride;
            fixed (byte* format = "bgr0\0"u8)
            {
                var parameters = stackalloc RenderParam[5];
                parameters[0] = new RenderParam { Type = 17, Data = size };
                parameters[1] = new RenderParam { Type = 18, Data = format };
                parameters[2] = new RenderParam { Type = 19, Data = &stride };
                parameters[3] = new RenderParam { Type = 20, Data = _pixels };
                parameters[4] = default;
                while (true)
                {
                    _wake.WaitOne();
                    if (_disposing)
                    {
                        return;
                    }
                    if ((RenderContextUpdate(_render) & 1) == 0)
                    {
                        continue;
                    }
                    var at = Stopwatch.GetTimestamp();
                    if (RenderContextRender(_render, parameters) < 0)
                    {
                        continue;
                    }
                    var code = 0;
                    for (var bit = 0; bit < 16; bit++)
                    {
                        if (_pixels[(150 * Stride) + ((10 + (bit * 20)) * 4) + 1] > 128)
                        {
                            code |= 1 << bit;
                        }
                    }
                    lock (_gate)
                    {
                        _frames.Add((at, code));
                    }
                }
            }
        }

        private void EventLoop()
        {
            while (true)
            {
                var e = QualitySwitchProbe.WaitEvent(_ctx, -1);
                var at = Stopwatch.GetTimestamp();
                string? text = null;
                var important = true;
                switch (e->EventId)
                {
                    case 1:
                        return;
                    case 2:
                        var log = (LogMessage*)e->Data;
                        text = $"[{Marshal.PtrToStringUTF8(log->Prefix)}] {Marshal.PtrToStringUTF8(log->Text)?.TrimEnd()}";
                        important = log->LogLevel <= 30;
                        break;
                    case 22:
                        var property = (EventProperty*)e->Data;
                        text = $"property {Marshal.PtrToStringUTF8(property->Name)} = {(property->Format == 1 ? Marshal.PtrToStringUTF8(*(nint*)property->Data) : "(unavailable)")}";
                        important = false;
                        break;
                    case 0:
                        break;
                    default:
                        text = $"event {e->EventId}";
                        important = e->EventId is EventPlaybackRestart or 7 or 8 or 17 or 20;
                        break;
                }
                lock (_gate)
                {
                    if (text is not null)
                    {
                        _notes.Add((at, $"{_name} {text}", important));
                    }
                    if (e->EventId is not (2 or 22 or 0))
                    {
                        _lastEvent = e->EventId;
                        _eventSerial++;
                    }
                }
            }
        }
    }

    private const int EventPlaybackRestart = 21;

    private static void Check(int status, string what)
    {
        if (status < 0)
        {
            throw new InvalidOperationException($"{what} failed with mpv error {status}");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RenderParam
    {
        public int Type;
        public void* Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Event
    {
        public int EventId;
        public int Error;
        public ulong ReplyUserData;
        public nint Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventProperty
    {
        public nint Name;
        public int Format;
        public nint Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LogMessage
    {
        public nint Prefix;
        public nint Level;
        public nint Text;
        public int LogLevel;
    }

    [LibraryImport(Lib, EntryPoint = "mpv_create")]
    private static partial nint Create();

    [LibraryImport(Lib, EntryPoint = "mpv_initialize")]
    private static partial int Initialize(nint ctx);

    [LibraryImport(Lib, EntryPoint = "mpv_terminate_destroy")]
    private static partial void TerminateDestroy(nint ctx);

    [LibraryImport(Lib, EntryPoint = "mpv_set_option_string", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SetOptionString(nint ctx, string name, string data);

    [LibraryImport(Lib, EntryPoint = "mpv_set_property_string", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SetPropertyString(nint ctx, string name, string data);

    [LibraryImport(Lib, EntryPoint = "mpv_get_property", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int GetProperty(nint ctx, string name, int format, void* data);

    [LibraryImport(Lib, EntryPoint = "mpv_get_property_string", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetPropertyString(nint ctx, string name);

    [LibraryImport(Lib, EntryPoint = "mpv_observe_property", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int ObserveProperty(nint ctx, ulong userData, string name, int format);

    [LibraryImport(Lib, EntryPoint = "mpv_command")]
    private static partial int Command(nint ctx, nint* args);

    [LibraryImport(Lib, EntryPoint = "mpv_request_log_messages", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int RequestLogMessages(nint ctx, string minLevel);

    [LibraryImport(Lib, EntryPoint = "mpv_wait_event")]
    private static partial Event* WaitEvent(nint ctx, double timeout);

    [LibraryImport(Lib, EntryPoint = "mpv_free")]
    private static partial void Free(nint data);

    [LibraryImport(Lib, EntryPoint = "mpv_render_context_create")]
    private static partial int RenderContextCreate(nint* result, nint ctx, RenderParam* parameters);

    [LibraryImport(Lib, EntryPoint = "mpv_render_context_set_update_callback")]
    private static partial void RenderContextSetUpdateCallback(nint render, delegate* unmanaged[Cdecl]<nint, void> callback, nint context);

    [LibraryImport(Lib, EntryPoint = "mpv_render_context_update")]
    private static partial ulong RenderContextUpdate(nint render);

    [LibraryImport(Lib, EntryPoint = "mpv_render_context_render")]
    private static partial int RenderContextRender(nint render, RenderParam* parameters);

    [LibraryImport(Lib, EntryPoint = "mpv_render_context_free")]
    private static partial void RenderContextFree(nint render);
}

/// <summary>Loopback HTTP server for one folder: ranged GETs, a fixed delay before each answer, an optional rate cap.</summary>
internal sealed class RangeServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly string _root;
    private readonly int _kbps;

    public RangeServer(string root, int latencyMs, int kbps)
    {
        _root = root;
        LatencyMs = latencyMs;
        _kbps = kbps;
        _listener.Start();
        _ = AcceptAsync();
    }

    public int LatencyMs { get; }

    public string Url(string file) => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/{file}";

    public void Dispose() => _listener.Stop();

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync();
                _ = Task.Run(() => ServeAsync(client));
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        try
        {
            using var _ = client;
            var stream = client.GetStream();
            var header = new StringBuilder();
            var one = new byte[1];
            while (!header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                if (await stream.ReadAsync(one) == 0)
                {
                    return;
                }
                header.Append((char)one[0]);
            }
            var lines = header.ToString().Split("\r\n");
            var path = Path.Combine(_root, Uri.UnescapeDataString(lines[0].Split(' ')[1].TrimStart('/')));
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            long start = 0, end = file.Length - 1;
            var range = lines.FirstOrDefault(l => l.StartsWith("Range:", StringComparison.OrdinalIgnoreCase));
            if (range is not null)
            {
                var parts = range[(range.IndexOf('=') + 1)..].Split('-');
                start = long.Parse(parts[0], CultureInfo.InvariantCulture);
                if (parts.Length > 1 && parts[1].Length > 0)
                {
                    end = long.Parse(parts[1], CultureInfo.InvariantCulture);
                }
            }
            await Task.Delay(LatencyMs);
            var head = range is null
                ? $"HTTP/1.1 200 OK\r\nContent-Length: {file.Length}\r\nAccept-Ranges: bytes\r\nContent-Type: video/mp4\r\nConnection: close\r\n\r\n"
                : $"HTTP/1.1 206 Partial Content\r\nContent-Length: {end - start + 1}\r\nContent-Range: bytes {start}-{end}/{file.Length}\r\nAccept-Ranges: bytes\r\nContent-Type: video/mp4\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
            file.Position = start;
            var buffer = new byte[32 * 1024];
            var left = end - start + 1;
            var watch = Stopwatch.StartNew();
            long sent = 0;
            while (left > 0)
            {
                var read = await file.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)));
                if (read == 0)
                {
                    break;
                }
                await stream.WriteAsync(buffer.AsMemory(0, read));
                left -= read;
                sent += read;
                if (_kbps > 0)
                {
                    var due = sent * 8.0 / (_kbps * 1000.0) - watch.Elapsed.TotalSeconds;
                    if (due > 0.005)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(due));
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            // The player dropped the connection (a seek or the end of the test).
        }
    }
}
