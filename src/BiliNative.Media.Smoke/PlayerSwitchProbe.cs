using System.Diagnostics;
using System.Runtime.InteropServices;
using BiliNative.Player;

namespace BiliNative.Media.Smoke;

/// <summary>
/// Runs a stream switch through the classes the app uses (<see cref="MpvPlayer"/> with every stream as a track,
/// <see cref="QualityBridge"/>, <see cref="MpvPlayer.SelectVariant"/>) with the app's video output, rendering into
/// two windows that are never shown, and a null audio device. Reports the timing of each stage, how far the
/// second player is from the main player's audio clock while it would cover it, how far the main player's own
/// picture is once it is back, and whether the audio clock ever left wall time.
/// Selected with <c>switch-probe --mode player</c>; the other options are those of <see cref="QualitySwitchProbe"/>.
/// </summary>
internal static partial class PlayerSwitchProbe
{
    public static int Run(string from, string to, string audio, double duration, double at, double speed, bool pauseFirst, (string Name, string Value)[] headers, IReadOnlyList<KeyValuePair<string, string>> options)
    {
        var windows = new nint[2];
        using var ready = new ManualResetEventSlim();
        var pump = new Thread(() =>
        {
            // Hidden pop-ups: mpv's own windows are children of these and belong to its threads, so the owners
            // have to answer messages.
            for (var i = 0; i < windows.Length; i++)
            {
                windows[i] = CreateWindowExW(0, "STATIC", null, 0x80000000, 0, 0, 1280, 720, 0, 0, 0, 0);
            }
            ready.Set();
            while (GetMessageW(out var message, 0, 0, 0) > 0)
            {
                DispatchMessageW(in message);
            }
        }) { IsBackground = true };
        pump.Start();
        ready.Wait();

        using var main = MpvPlayer.Create(windows[0], [new("ao", "null"), .. options]);
        var userAgent = headers.FirstOrDefault(h => h.Name == "user-agent").Value ?? "probe";
        var referer = headers.FirstOrDefault(h => h.Name == "referrer").Value ?? "http://127.0.0.1/";
        main.SetHttpHeaders(userAgent, referer);
        var restarted = new ManualResetEventSlim();
        var flowing = new ManualResetEventSlim();
        long stoppedAt = 0, flowedAt = 0;
        main.PlaybackRestarted += restarted.Set;
        main.VideoFlowChanged += flow =>
        {
            if (flow)
            {
                flowedAt = Stopwatch.GetTimestamp();
                flowing.Set();
            }
            else
            {
                stoppedAt = Stopwatch.GetTimestamp();
                flowing.Reset();
            }
        };
        main.LogMessage += (prefix, text) => Console.WriteLine($"    mpv {prefix}: {text}");

        VideoVariant[] variants = [new("from", from, "h264", 0, 0), new("to", to, "h264", 0, 0)];
        main.Load(new MediaSource(from, audio) { Variants = variants, DurationSeconds = duration });
        if (!restarted.Wait(TimeSpan.FromSeconds(20)))
        {
            Console.WriteLine("  [FAIL] the file with two tracks did not start");
            return 1;
        }
        main.SetSpeed(speed);
        Thread.Sleep(TimeSpan.FromSeconds(at));
        Console.WriteLine(FormattableString.Invariant(
            $"  playing: track={main.GetPropertyString("current-tracks/video/title")} w={main.GetPropertyString("video-params/w")} hwdec={main.GetPropertyString("hwdec-current")} duration={main.GetPropertyDouble("duration"):0.0} fps={main.GetPropertyDouble("container-fps"):0.##}/{main.GetPropertyDouble("current-tracks/video/demux-fps"):0.##}/{main.GetPropertyDouble("estimated-vf-fps"):0.##} vo={main.GetPropertyString("current-vo")}"));

        using var bridge = new QualityBridge(main, userAgent, referer, line => Console.WriteLine("  bridge: " + line));
        var samples = new List<(long At, double Audio, double? Bridge, double? Picture)>();
        var sampling = true;
        var sampler = new Thread(() =>
        {
            while (Volatile.Read(ref sampling))
            {
                var before = Stopwatch.GetTimestamp();
                double? clock, second, picture;
                long middle;
                try
                {
                    clock = main.GetPropertyDouble("audio-pts");
                    middle = Stopwatch.GetTimestamp();
                    second = bridge.Position;
                    picture = main.GetPropertyDouble("time-pos");
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                if (clock is { } value && Stopwatch.GetElapsedTime(before).TotalMilliseconds < 3)
                {
                    lock (samples)
                    {
                        samples.Add((before + (middle - before) / 2, value, second, picture));
                    }
                }
                Thread.Sleep(4);
            }
        }) { IsBackground = true };
        sampler.Start();
        Thread.Sleep(500);

        var requested = Stopwatch.GetTimestamp();
        long covered = 0;
        if (pauseFirst)
        {
            main.Pause();
            Thread.Sleep(300);
        }
        else
        {
            if (!bridge.StartAsync(windows[1], to, mirrored: false, CancellationToken.None).GetAwaiter().GetResult())
            {
                // The main player was never touched: it plays on.
                Thread.Sleep(1500);
                Volatile.Write(ref sampling, false);
                sampler.Join();
                var steps = samples.Zip(samples.Skip(1), (a, b) => (b.Audio - a.Audio) * 1000 / speed - Stopwatch.GetElapsedTime(a.At, b.At).TotalMilliseconds).ToList();
                Console.WriteLine(FormattableString.Invariant(
                    $"  the bridge was not ready; main player still on track={main.GetPropertyString("current-tracks/video/title")}, audio clock largest step against wall time {steps.MaxBy(Math.Abs):0.0} ms"));
                return 1;
            }
            covered = Stopwatch.GetTimestamp();
        }

        flowing.Reset();
        var selectedAt = Stopwatch.GetTimestamp();
        if (!main.SelectVariant("to"))
        {
            Console.WriteLine("  [FAIL] no such track");
            return 1;
        }
        var back = flowing.Wait(TimeSpan.FromSeconds(pauseFirst ? 3 : 15));
        var inStep = false;
        for (var i = 0; i < 400 && !(inStep = main.IsPictureInStep(0.12 * Math.Max(1, speed))); i++)
        {
            Thread.Sleep(25);
        }
        var inStepAt = Stopwatch.GetTimestamp();
        var uncovered = inStepAt + Stopwatch.Frequency * 15 / 100;
        Thread.Sleep(150);
        bridge.Stop();
        main.EndVariantCatchUp();
        Thread.Sleep(3000);
        Volatile.Write(ref sampling, false);
        sampler.Join();

        Console.WriteLine(FormattableString.Invariant(
            $"  stages: bridge in step {Stopwatch.GetElapsedTime(requested, covered == 0 ? requested : covered).TotalMilliseconds:0} ms after the request; picture of the main player stopped {Stopwatch.GetElapsedTime(selectedAt, stoppedAt).TotalMilliseconds:0} ms after the selection and {(back ? FormattableString.Invariant($"was back after {Stopwatch.GetElapsedTime(selectedAt, flowedAt).TotalMilliseconds:0} ms") : "did not report frames again (expected while paused)")}; in step with the audio {(inStep ? FormattableString.Invariant($"after {Stopwatch.GetElapsedTime(selectedAt, inStepAt).TotalMilliseconds:0} ms") : "never")}"));
        Console.WriteLine(FormattableString.Invariant(
            $"  after: track={main.GetPropertyString("current-tracks/video/title")} w={main.GetPropertyString("video-params/w")} hwdec={main.GetPropertyString("hwdec-current")} time-pos={main.GetPropertyDouble("time-pos"):0.00} cache-end={main.GetPropertyDouble("demuxer-cache-time"):0.00} duration={main.GetPropertyDouble("duration"):0.0} fps={main.GetPropertyDouble("container-fps"):0.##}/{main.GetPropertyDouble("current-tracks/video/demux-fps"):0.##}/{main.GetPropertyDouble("estimated-vf-fps"):0.##} frame={main.GetPropertyString("video-frame-info/picture-type")}"));

        // While the cover is on, the viewer sees the second player: its frame against the audio clock.
        double bridgeMin = double.MaxValue, bridgeMax = double.MinValue, pictureMin = double.MaxValue, pictureMax = double.MinValue, worstStep = 0;
        double longestStill = 0;
        long lastChange = 0;
        var stalls = 0;
        for (var i = 1; i < samples.Count; i++)
        {
            var (time, clock, second, picture) = samples[i];
            if (covered != 0 && time >= covered && time < uncovered && second is { } position)
            {
                bridgeMin = Math.Min(bridgeMin, (position - clock) * 1000);
                bridgeMax = Math.Max(bridgeMax, (position - clock) * 1000);
            }
            if (time >= uncovered && picture is { } shown && !pauseFirst)
            {
                pictureMin = Math.Min(pictureMin, (shown - clock) * 1000);
                pictureMax = Math.Max(pictureMax, (shown - clock) * 1000);
                if (lastChange == 0 || shown != samples[i - 1].Picture)
                {
                    if (lastChange != 0)
                    {
                        longestStill = Math.Max(longestStill, Stopwatch.GetElapsedTime(lastChange, time).TotalMilliseconds);
                    }
                    lastChange = time;
                }
            }
            var wall = Stopwatch.GetElapsedTime(samples[i - 1].At, time).TotalMilliseconds;
            var step = (clock - samples[i - 1].Audio) * 1000 / speed - wall;
            if (!pauseFirst && Math.Abs(step) > Math.Abs(worstStep))
            {
                worstStep = step;
            }
            if (!pauseFirst && Math.Abs(step) > 30)
            {
                stalls++;
            }
        }
        if (covered != 0)
        {
            Console.WriteLine(FormattableString.Invariant(
                $"  cover: frame of the second player minus the audio clock {bridgeMin:0} … {bridgeMax:0} ms; afterwards frame of the main player minus the audio clock {pictureMin:0} … {pictureMax:0} ms, its longest still {longestStill:0} ms"));
        }
        Console.WriteLine(FormattableString.Invariant(
            $"  audio clock: {samples.Count} samples, largest step against wall time {worstStep:0.0} ms, stalls over 30 ms: {stalls}"));
        return 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nint WParam;
        public nint LParam;
        public uint Time;
        public int X;
        public int Y;
    }

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowExW(
        uint exStyle, string className, string? windowName, uint style, int x, int y, int width, int height,
        nint parent, nint menu, nint instance, nint param);

    [LibraryImport("user32.dll")]
    private static partial int GetMessageW(out Message message, nint window, uint min, uint max);

    [LibraryImport("user32.dll")]
    private static partial nint DispatchMessageW(in Message message);
}
