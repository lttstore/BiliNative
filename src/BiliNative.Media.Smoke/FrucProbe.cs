using System.Diagnostics;
using System.Globalization;
using BiliNative.Network;
using BiliNative.Network.Models;
using BiliNative.Network.Session;
using BiliNative.Player;

namespace BiliNative.Media.Smoke;

/// <summary>
/// Frame interpolation with <c>fruc_vulkan</c> in a player that starts out the way the app creates it (D3D11), and
/// is switched to Vulkan and back while it plays.
/// <code>
/// fruc-probe --bvid &lt;BV id&gt; [--qn 80] --device "&lt;Vulkan device name&gt;" [--fps 60] [--perf fast] [--grid 4]
///            [--seconds 8] [--opt name=value]...
/// </code>
/// Each phase reports how far playback advanced against the time that passed (below 1 it does not keep up, whatever
/// the drop counters say), the output frame rate, the A/V offset and the renderer and decoder in use.
/// </summary>
internal static class FrucProbe
{
    private const string Referer = "https://www.bilibili.com/";

    public static async Task<int> RunAsync(string[] args)
    {
        var seconds = Arg(args, "--seconds") is { } s ? double.Parse(s, CultureInfo.InvariantCulture) : 8;
        var device = Arg(args, "--device") ?? throw new ArgumentException("--device is required");
        var fps = Arg(args, "--fps") ?? "60";
        var perf = Arg(args, "--perf") ?? "fast";
        var grid = Arg(args, "--grid") ?? "4";
        var bvid = Arg(args, "--bvid") ?? throw new ArgumentException("--bvid is required");
        var qn = Arg(args, "--qn") is { } q ? int.Parse(q, CultureInfo.InvariantCulture) : VideoQuality.P1080;
        var options = new List<KeyValuePair<string, string>> { new("ao", "null") };
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--opt" && args[i + 1].IndexOf('=') is > 0 and var eq)
            {
                options.Add(new(args[i + 1][..eq], args[i + 1][(eq + 1)..]));
            }
        }

        using var client = new BiliClient(new BiliClientOptions(), new InMemoryDeviceIdentityStore());
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var detail = await client.Video.GetDetailAsync(bvid, cts.Token);
        var play = await client.Player.GetPlayUrlAsync(new PlayUrlRequest { Bvid = bvid, Cid = detail.Cid, Quality = qn, TryLook = true }, cts.Token);
        var stream = play.Videos.Where(v => v.CodecId == VideoCodec.Avc && v.Id <= qn).MaxBy(v => v.Id)
            ?? throw new InvalidOperationException("no AVC stream");
        var sound = play.Audios.MaxBy(a => a.Bandwidth) ?? throw new InvalidOperationException("no audio stream");
        Console.WriteLine($"== {bvid}: video {stream.Id} {stream.Codecs} {stream.Width}x{stream.Height} @ {stream.FrameRate} fps");

        using var window = new FrcProbe.ProbeWindow(960, 540);
        using var restarted = new AutoResetEvent(false);
        options.Add(new("vulkan-device", device));
        using var player = MpvPlayer.Create(window.Handle, options);
        player.SetHttpHeaders(client.Options.UserAgent, Referer);
        player.LogMessage += (prefix, text) => Console.WriteLine($"    mpv {prefix}: {text}");
        player.PlaybackRestarted += () => restarted.Set();
        player.Load(new MediaSource(stream.BaseUrl, sound.BaseUrl));
        if (!restarted.WaitOne(TimeSpan.FromSeconds(30)))
        {
            Console.WriteLine("  [FAIL] playback did not start");
            return 1;
        }
        Thread.Sleep(2000);

        var ok = Phase(player, "D3D11 (as the app starts)", seconds);

        var watch = Stopwatch.StartNew();
        void Set(string name, string value)
        {
            var step = Stopwatch.StartNew();
            player.SetProperty(name, value);
            Console.WriteLine($"  set {name}={value} in {step.ElapsedMilliseconds} ms");
        }
        if (args.Contains("--api-first"))
        {
            Set("gpu-api", "vulkan");
            Set("hwdec", "vulkan");
        }
        else
        {
            Set("hwdec", "vulkan");
            Set("gpu-api", "vulkan");
        }
        Console.WriteLine($"  set Vulkan options in {watch.ElapsedMilliseconds} ms");
        Recover(player);
        Thread.Sleep(1500);
        Phase(player, "after setting the Vulkan options", 3);

        watch.Restart();
        player.Command("vf", "add", $"@fruc:fruc_vulkan=fps={fps}:perf={perf}:grid={grid}");
        Console.WriteLine($"  added the filter in {watch.ElapsedMilliseconds} ms");
        Thread.Sleep(2000);
        ok &= Phase(player, $"Vulkan + fruc_vulkan fps={fps} {perf}/{grid}", seconds);

        watch.Restart();
        player.Command("vf", "remove", "@fruc");
        if (args.Contains("--api-first"))
        {
            Set("gpu-api", "d3d11");
            Set("hwdec", "d3d11va,auto-safe");
        }
        else
        {
            Set("hwdec", "d3d11va,auto-safe");
            Set("gpu-api", "d3d11");
        }
        Console.WriteLine($"  back to D3D11 in {watch.ElapsedMilliseconds} ms");
        Recover(player);
        Thread.Sleep(2000);
        ok &= Phase(player, "back on D3D11", seconds);
        return ok ? 0 : 1;
    }

    /// <summary>A renderer that failed to start takes the video track with it: select it again.</summary>
    private static void Recover(MpvPlayer player)
    {
        if (player.GetPropertyString("current-vo") is null)
        {
            Console.WriteLine($"  no renderer (vid={player.GetPropertyString("vid")}), selecting the video again");
            player.SetProperty("vid", "auto");
        }
    }

    private static bool Phase(MpvPlayer player, string name, double seconds)
    {
        string S(string n) => player.GetPropertyString(n) ?? "-";
        double D(string n) => player.GetPropertyDouble(n) ?? double.NaN;
        Console.WriteLine();
        Console.WriteLine($"== {name}");
        Console.WriteLine($"  vo={S("current-vo")} context={S("current-gpu-context")} hwdec={S("hwdec-current")} vf=\"{S("vf")}\" " +
            $"out={S("video-out-params/hw-pixelformat")}/{S("video-out-params/pixelformat")}");
        var startPos = D("time-pos");
        var wall = Stopwatch.StartNew();
        var maxLate = 0.0;
        while (wall.Elapsed.TotalSeconds < seconds)
        {
            Thread.Sleep(1000);
            maxLate = Math.Max(maxLate, Math.Abs(D("avsync")));
        }
        var rate = (D("time-pos") - startPos) / wall.Elapsed.TotalSeconds;
        Console.WriteLine(FormattableString.Invariant(
            $"  progress x{rate:0.000}, vf-fps {D("estimated-vf-fps"):0.00}, display {D("display-fps"):0.##} Hz, |avsync| max {maxLate * 1000:0} ms, drops {S("frame-drop-count")}/{S("decoder-frame-drop-count")}"));
        return rate > 0.95;
    }

    private static string? Arg(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
