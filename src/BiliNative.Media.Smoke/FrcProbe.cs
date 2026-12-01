using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using BiliNative.Network;
using BiliNative.Network.Models;
using BiliNative.Network.Session;
using BiliNative.Player;

namespace BiliNative.Media.Smoke;

/// <summary>
/// Real-time frame interpolation with AMD AMF FRC (FFmpeg's <c>frc_amf</c>) inside the app's player.
/// Plays a source through <see cref="MpvPlayer"/> (the app's options: gpu-next on D3D11, zero-copy d3d11va) in a
/// small window, with and without the filter, and reports the output frame rate, frame drops, A/V offset, the
/// process's CPU load and its GPU engine load (Windows "GPU Engine" counters).
/// <code>
/// frc-probe [--src &lt;file|url&gt; | --bvid &lt;BV id&gt; [--qn 80]] [--vf &lt;lavfi graph&gt;] [--compare] [--seconds 12]
///           [--opt name=value]... [--behaviour] [--shots &lt;folder&gt;] [--log &lt;mpv log file&gt;]
/// </code>
/// <c>--vf</c> replaces the default filter (<see cref="DefaultFilter"/>) with any mpv filter, e.g.
/// <c>lavfi=[frc_amf,hwdownload,format=nv12]</c>; it is installed as <c>@frc:&lt;filter&gt;</c>.
/// <c>--compare</c> measures the same source without the filter first; <c>--vf none</c> measures only without it.
/// <c>--behaviour</c> adds pause/resume, seeks, runtime toggling and a scene-cut free A/V check;
/// <c>--shots</c> saves consecutive output frames (every second one is interpolated).
/// </summary>
internal static partial class FrcProbe
{
    /// <summary>
    /// mpv's own AMF FRC filter: takes the decoder's zero-copy D3D11 frames and hands D3D11 frames back to the VO.
    /// </summary>
    public const string DefaultFilter = "amf_frc=mv-search=performance";

    private const string Referer = "https://www.bilibili.com/";

    public static async Task<int> RunAsync(string[] args)
    {
        var seconds = DoubleArg(args, "--seconds") ?? 12;
        var graph = StringArg(args, "--vf") ?? DefaultFilter;
        var shots = StringArg(args, "--shots");
        var log = StringArg(args, "--log");
        var behaviour = args.Contains("--behaviour");
        var options = new List<KeyValuePair<string, string>> { new("ao", "null") };
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--opt" && args[i + 1].IndexOf('=') is > 0 and var eq)
            {
                options.Add(new(args[i + 1][..eq], args[i + 1][(eq + 1)..]));
            }
        }
        if (log is not null)
        {
            options.Add(new("log-file", Path.GetFullPath(log)));
        }

        string video, userAgent = "BiliNative.Media.Smoke";
        string? audio = null;
        if (StringArg(args, "--bvid") is { } bvid)
        {
            using var client = new BiliClient(new BiliClientOptions(), new InMemoryDeviceIdentityStore());
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            var detail = await client.Video.GetDetailAsync(bvid, cts.Token);
            var qn = (int)(DoubleArg(args, "--qn") ?? VideoQuality.P1080);
            var play = await client.Player.GetPlayUrlAsync(new PlayUrlRequest { Bvid = bvid, Cid = detail.Cid, Quality = qn, TryLook = true }, cts.Token);
            var stream = play.Videos.Where(v => v.CodecId == VideoCodec.Avc && v.Id <= qn).MaxBy(v => v.Id)
                ?? play.Videos.Where(v => v.CodecId == VideoCodec.Avc).MinBy(v => v.Id)
                ?? throw new InvalidOperationException("no AVC stream");
            var sound = play.Audios.MaxBy(a => a.Bandwidth) ?? throw new InvalidOperationException("no audio stream");
            Console.WriteLine($"== {bvid} \"{detail.Title}\": video {stream.Id} {stream.Codecs} {stream.Width}x{stream.Height} @ {stream.FrameRate} fps, audio {sound.Codecs}");
            video = stream.BaseUrl;
            audio = sound.BaseUrl;
            userAgent = client.Options.UserAgent;
        }
        else
        {
            video = StringArg(args, "--src") ?? throw new ArgumentException("--src or --bvid is required");
            if (File.Exists(video))
            {
                video = Path.GetFullPath(video);
            }
            Console.WriteLine($"== {video}");
        }

        Console.WriteLine($"  AMF runtime: {AmfRuntimeVersion() ?? "not installed (amfrt64.dll missing)"}; frame rate conversion on D3D11 needs 1.4.34 or newer");

        using var window = new ProbeWindow(640, 360);
        var results = new List<(string Name, Measurement M)>();
        var withFilter = graph != "none";
        if (!withFilter || args.Contains("--compare"))
        {
            results.Add(("off", Session(window.Handle, video, audio, userAgent, null, options, seconds, behaviour && !withFilter, withFilter ? null : shots)));
        }
        if (withFilter)
        {
            results.Add(("on", Session(window.Handle, video, audio, userAgent, graph, options, seconds, behaviour, shots)));
        }

        Console.WriteLine();
        Console.WriteLine("== Summary");
        Console.WriteLine("  filter | out fps (vo) | container fps | display fps | drops vo/dec | delayed | mistimed | |avsync| max ms | CPU % | GPU % by engine");
        foreach (var (name, m) in results)
        {
            Console.WriteLine(FormattableString.Invariant(
                $"  {name,-6} | {m.OutputFps,12:0.00} | {m.ContainerFps,13:0.###} | {m.DisplayFps,11:0.##} | {m.VoDrops,4}/{m.DecoderDrops,-5} | {m.Delayed,7} | {m.Mistimed,8} | {m.MaxAvSyncMs,15:0.0} | {m.CpuPercent,5:0.0} | {m.Gpu}"));
        }
        return results.All(r => r.M.Ok) ? 0 : 1;
    }

    private sealed record Measurement(bool Ok, double OutputFps, double ContainerFps, double DisplayFps, long VoDrops, long DecoderDrops,
        long Delayed, long Mistimed, double MaxAvSyncMs, double CpuPercent, string Gpu);

    private static Measurement Session(nint window, string video, string? audio, string userAgent, string? graph,
        IReadOnlyList<KeyValuePair<string, string>> options, double seconds, bool behaviour, string? shots)
    {
        Console.WriteLine();
        Console.WriteLine(graph is null ? "== Without the filter" : $"== With vf=@frc:{graph}");
        var errors = new List<string>();

        // Declared before the player, so disposed after it: the player's event thread sets it until the player is gone.
        using var restarted = new AutoResetEvent(false);
        using var player = MpvPlayer.Create(window, graph is null ? options : [.. options, new("vf", $"@frc:{graph}")]);
        player.SetHttpHeaders(userAgent, Referer);
        player.LogMessage += (prefix, text) =>
        {
            lock (errors)
            {
                errors.Add($"{prefix}: {text}");
            }
            Console.WriteLine($"    mpv {prefix}: {text}");
        };
        player.PlaybackRestarted += () => restarted.Set();

        var loadWatch = Stopwatch.StartNew();
        player.Load(new MediaSource(video, audio));
        if (!restarted.WaitOne(TimeSpan.FromSeconds(30)))
        {
            Console.WriteLine("  [FAIL] playback did not start within 30 s");
            return new Measurement(false, 0, 0, 0, 0, 0, 0, 0, 0, 0, "-");
        }
        Console.WriteLine(FormattableString.Invariant($"  first frame after {loadWatch.Elapsed.TotalMilliseconds:0} ms"));
        Thread.Sleep(3000);

        var p = player;
        string S(string name) => p.GetPropertyString(name) ?? "-";
        double D(string name) => p.GetPropertyDouble(name) ?? double.NaN;
        Console.WriteLine($"  hwdec={S("hwdec-current")} vo-in={S("video-out-params/hw-pixelformat")}/{S("video-out-params/pixelformat")} " +
            $"{S("video-out-params/w")}x{S("video-out-params/h")} vf=\"{S("vf")}\" video-sync={S("video-sync")}");
        string? disabled;
        lock (errors)
        {
            disabled = graph is null || !errors.Any(e => e.Contains("Disabling filter frc", StringComparison.Ordinal))
                ? null
                : string.Join(" | ", errors.Where(e => !e.StartsWith("vf:", StringComparison.Ordinal)).Take(3));
        }
        if (disabled is not null)
        {
            Console.WriteLine($"  [FAIL] mpv disabled the filter: {disabled}");
        }

        var start = Counters(player);
        var process = Process.GetCurrentProcess();
        var cpuStart = process.TotalProcessorTime;
        var gpu = GpuSampler.Start(Environment.ProcessId, (int)seconds);
        var wall = Stopwatch.StartNew();
        var maxAvSync = 0.0;
        while (wall.Elapsed.TotalSeconds < seconds)
        {
            Thread.Sleep(1000);
            var avsync = D("avsync");
            var lead = D("audio-pts") - D("time-pos");
            if (!double.IsNaN(avsync))
            {
                maxAvSync = Math.Max(maxAvSync, Math.Abs(avsync) * 1000);
            }
            Console.WriteLine(FormattableString.Invariant(
                $"    t={D("time-pos"),7:0.000} vf-fps={D("estimated-vf-fps"),6:0.00} avsync={avsync * 1000,6:0.0} ms audio-video={lead * 1000,6:0.0} ms drops={S("frame-drop-count")}/{S("decoder-frame-drop-count")} delayed={S("vo-delayed-frame-count")} mistimed={S("mistimed-frame-count")}"));
        }
        process.Refresh();
        var cpu = (process.TotalProcessorTime - cpuStart).TotalSeconds / wall.Elapsed.TotalSeconds / Environment.ProcessorCount * 100;
        var end = Counters(player);
        var gpuText = gpu.Finish();
        var measurement = new Measurement(
            disabled is null,
            D("estimated-vf-fps"),
            D("container-fps"),
            D("display-fps"),
            end.VoDrops - start.VoDrops,
            end.DecoderDrops - start.DecoderDrops,
            end.Delayed - start.Delayed,
            end.Mistimed - start.Mistimed,
            maxAvSync,
            cpu,
            gpuText);
        Console.WriteLine(FormattableString.Invariant(
            $"  measured over {wall.Elapsed.TotalSeconds:0.0} s: estimated-vf-fps {measurement.OutputFps:0.00}, CPU {cpu:0.0} % of all cores, GPU {gpuText}"));

        if (shots is not null)
        {
            Screenshots(player, shots, graph is null ? "off" : "on");
        }
        if (behaviour)
        {
            Behaviour(player, graph, restarted);
        }
        return measurement;
    }

    private readonly record struct CounterSet(long VoDrops, long DecoderDrops, long Delayed, long Mistimed);

    private static CounterSet Counters(MpvPlayer player)
    {
        long L(string name) => long.TryParse(player.GetPropertyString(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;
        return new CounterSet(L("frame-drop-count"), L("decoder-frame-drop-count"), L("vo-delayed-frame-count"), L("mistimed-frame-count"));
    }

    /// <summary>Pauses and saves four consecutive output frames (frame-step) with their timestamps.</summary>
    private static void Screenshots(MpvPlayer player, string folder, string tag)
    {
        Directory.CreateDirectory(folder);
        player.Pause();
        Thread.Sleep(300);
        for (var i = 0; i < 4; i++)
        {
            var pos = player.GetPropertyDouble("time-pos") ?? double.NaN;
            var file = Path.Combine(Path.GetFullPath(folder), FormattableString.Invariant($"{tag}-{i}-{pos:0.000}.png"));
            player.Command("screenshot-to-file", file, "video");
            Console.WriteLine($"  screenshot {file}");
            player.Command("frame-step");
            Thread.Sleep(400);
        }
        player.Play();
        Thread.Sleep(1000);
    }

    private static void Behaviour(MpvPlayer player, string? graph, AutoResetEvent restarted)
    {
        double Fps() => player.GetPropertyDouble("estimated-vf-fps") ?? double.NaN;

        Console.WriteLine("  -- pause 2 s, resume");
        player.Pause();
        Thread.Sleep(2000);
        var before = player.GetPropertyDouble("time-pos") ?? 0;
        var watch = Stopwatch.StartNew();
        player.Play();
        WaitAdvance(player, before, watch);
        Thread.Sleep(2500);
        Console.WriteLine(FormattableString.Invariant($"     after resume: vf-fps {Fps():0.00}, avsync {(player.GetPropertyDouble("avsync") ?? 0) * 1000:0.0} ms"));

        var duration = player.GetPropertyDouble("duration") ?? 30;
        foreach (var fraction in new[] { 0.6, 0.25, 0.8 })
        {
            restarted.Reset();
            watch.Restart();
            player.Seek(duration * fraction);
            var ok = restarted.WaitOne(TimeSpan.FromSeconds(10));
            var restart = watch.Elapsed.TotalMilliseconds;
            Thread.Sleep(2500);
            Console.WriteLine(FormattableString.Invariant(
                $"  -- seek to {duration * fraction:0.0} s: {(ok ? $"playback-restart after {restart:0} ms" : "NO playback-restart within 10 s")}, then t={player.GetPropertyDouble("time-pos"):0.000} vf-fps {Fps():0.00} avsync {(player.GetPropertyDouble("avsync") ?? 0) * 1000:0.0} ms"));
        }

        if (graph is null)
        {
            return;
        }

        Console.WriteLine("  -- runtime option change through vf-command (frc_amf enable=0)");
        try
        {
            player.Command("vf-command", "frc", "enable", "0");
            Console.WriteLine("     accepted");
        }
        catch (InvalidOperationException e)
        {
            Console.WriteLine($"     rejected: {e.Message}");
        }
        Thread.Sleep(2000);
        Console.WriteLine(FormattableString.Invariant($"     vf-fps {Fps():0.00}"));

        foreach (var (verb, label) in new[] { ("remove", "@frc"), ("add", $"@frc:{graph}") })
        {
            var pos = player.GetPropertyDouble("time-pos") ?? 0;
            watch.Restart();
            try
            {
                player.Command("vf", verb, label);
            }
            catch (InvalidOperationException e)
            {
                Console.WriteLine($"  -- vf {verb}: failed: {e.Message}");
                continue;
            }
            var command = watch.Elapsed.TotalMilliseconds;
            WaitAdvance(player, pos, watch);
            Thread.Sleep(2500);
            Console.WriteLine(FormattableString.Invariant(
                $"  -- vf {verb} {label}: command {command:0} ms; vf=\"{player.GetPropertyString("vf")}\" vf-fps {Fps():0.00} avsync {(player.GetPropertyDouble("avsync") ?? 0) * 1000:0.0} ms drops {player.GetPropertyString("frame-drop-count")}"));
        }
    }

    private static void WaitAdvance(MpvPlayer player, double from, Stopwatch watch)
    {
        while (watch.Elapsed.TotalSeconds < 10)
        {
            if ((player.GetPropertyDouble("time-pos") ?? from) > from + 0.05)
            {
                Console.WriteLine(FormattableString.Invariant($"     picture moving again after {watch.Elapsed.TotalMilliseconds:0} ms"));
                return;
            }
            Thread.Sleep(10);
        }
        Console.WriteLine("     picture did not move within 10 s");
    }

    /// <summary>Samples <c>\GPU Engine(pid_N_*)\Utilization Percentage</c> once a second through Get-Counter.</summary>
    private sealed class GpuSampler
    {
        private readonly Process _process;
        private readonly List<string> _lines = [];

        private GpuSampler(Process process)
        {
            _process = process;
        }

        public static GpuSampler Start(int pid, int samples)
        {
            var script = $"Get-Counter -Counter '\\GPU Engine(pid_{pid}_*)\\Utilization Percentage' -SampleInterval 1 -MaxSamples {Math.Max(1, samples - 1)} -ErrorAction SilentlyContinue | " +
                "ForEach-Object { $_.CounterSamples | ForEach-Object { $_.InstanceName + '=' + $_.CookedValue }; '--' }";
            var info = new ProcessStartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", script])
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            var sampler = new GpuSampler(Process.Start(info) ?? throw new InvalidOperationException("powershell did not start"));
            sampler._process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is { } line)
                {
                    lock (sampler._lines)
                    {
                        sampler._lines.Add(line);
                    }
                }
            };
            sampler._process.BeginOutputReadLine();
            return sampler;
        }

        /// <summary>Average utilization per adapter (LUID low part) and engine type over the samples taken.</summary>
        public string Finish()
        {
            if (!_process.WaitForExit(TimeSpan.FromSeconds(15)))
            {
                _process.Kill();
            }
            _process.WaitForExit();
            var sums = new Dictionary<string, double>();
            var samples = 0;
            var current = new Dictionary<string, double>();
            lock (_lines)
            {
                foreach (var line in _lines)
                {
                    if (line == "--")
                    {
                        samples++;
                        foreach (var (key, value) in current)
                        {
                            sums[key] = sums.GetValueOrDefault(key) + value;
                        }
                        current.Clear();
                        continue;
                    }
                    var eq = line.LastIndexOf('=');
                    var name = eq > 0 ? line[..eq] : line;
                    var luid = Between(name, "_luid_", "_phys_");
                    var engine = name[(name.LastIndexOf("engtype_", StringComparison.Ordinal) + 8)..];
                    if (eq > 0 && double.TryParse(line[(eq + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                    {
                        var key = $"{luid[^4..]}:{engine}";
                        current[key] = current.GetValueOrDefault(key) + v;
                    }
                }
            }
            return samples == 0
                ? "no samples"
                : string.Join(' ', sums.Where(s => s.Value / samples >= 0.5).OrderBy(s => s.Key)
                    .Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.Key}={s.Value / samples:0.0}")));
        }

        private static string Between(string text, string from, string to)
        {
            var a = text.IndexOf(from, StringComparison.Ordinal);
            var b = text.IndexOf(to, StringComparison.Ordinal);
            return a >= 0 && b > a ? text[(a + from.Length)..b] : "????";
        }
    }

    /// <summary>A small always-on-top pop-up that never takes focus, owned by a message-pump thread.</summary>
    internal sealed class ProbeWindow : IDisposable
    {
        private const uint WmClose = 0x0010;
        private const uint WmQuit = 0x0012;
        private readonly Thread _pump;
        private uint _threadId;

        public ProbeWindow(int width, int height)
        {
            using var ready = new ManualResetEventSlim();
            _pump = new Thread(() =>
            {
                _threadId = GetCurrentThreadId();
                // WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE; WS_POPUP | WS_VISIBLE.
                Handle = CreateWindowExW(0x08000088, "STATIC", "frc-probe", 0x90000000, 40, 40, width, height, 0, 0, 0, 0);
                ready.Set();
                while (GetMessageW(out var message, 0, 0, 0) > 0)
                {
                    DispatchMessageW(in message);
                }
            }) { IsBackground = true };
            _pump.Start();
            ready.Wait();
        }

        public nint Handle { get; private set; }

        public void Dispose()
        {
            PostMessageW(Handle, WmClose, 0, 0);
            PostThreadMessageW(_threadId, WmQuit, 0, 0);
            _pump.Join(TimeSpan.FromSeconds(3));
        }
    }

    /// <summary>The AMF runtime the AMD driver installs (amfrt64.dll, AMFQueryVersion), or null without one.</summary>
    private static unsafe string? AmfRuntimeVersion()
    {
        if (!NativeLibrary.TryLoad("amfrt64.dll", out var library))
        {
            return null;
        }
        try
        {
            if (!NativeLibrary.TryGetExport(library, "AMFQueryVersion", out var export))
            {
                return "present, without AMFQueryVersion";
            }
            ulong version = 0;
            var status = ((delegate* unmanaged<ulong*, int>)export)(&version);
            return status != 0
                ? $"AMFQueryVersion failed ({status})"
                : $"{version >> 48}.{(version >> 32) & 0xFFFF}.{(version >> 16) & 0xFFFF}.{version & 0xFFFF}";
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }

    private static string? StringArg(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static double? DoubleArg(string[] args, string name) =>
        StringArg(args, name) is { } text && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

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

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostThreadMessageW(uint threadId, uint message, nint wParam, nint lParam);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();
}
