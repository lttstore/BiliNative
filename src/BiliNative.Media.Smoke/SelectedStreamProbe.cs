using System.Diagnostics;
using System.Runtime.InteropServices;
using BiliNative.Network;
using BiliNative.Network.Models;
using BiliNative.Network.Session;
using BiliNative.Player;

namespace BiliNative.Media.Smoke;

/// <summary>
/// Plays the 精选 stream the way the main window's 精选 page does: one <see cref="MpvPlayer"/> with the page's
/// options, rendering into a window that is never shown, with a null audio device, loads one entry after another.
/// Checks that each entry reaches its first frame and plays on, that pause holds the position, and that a load with
/// a start position begins there (the hand-over to the player window). Read-only requests, anonymous.
/// Selected with <c>selected-probe [--count N]</c>.
/// </summary>
internal static partial class SelectedStreamProbe
{
    /// <summary>The options the 精选 page adds to the player defaults: a smaller cache for a second player.</summary>
    public static readonly KeyValuePair<string, string>[] PageOptions =
    [
        new("demuxer-max-bytes", "64MiB"),
        new("demuxer-max-back-bytes", "16MiB"),
    ];

    private const string Referer = "https://www.bilibili.com/";

    public static int Run(string[] args)
    {
        var count = 3;
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--count")
            {
                count = Math.Clamp(int.Parse(args[i + 1], System.Globalization.CultureInfo.InvariantCulture), 1, 10);
            }
        }

        var failures = 0;
        void Check(bool condition, string name)
        {
            if (!condition)
            {
                failures++;
            }
            Console.WriteLine($"  [{(condition ? "ok" : "FAIL")}] {name}");
        }

        using var client = new BiliClient(new BiliClientOptions(), new InMemoryDeviceIdentityStore());
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var ct = cts.Token;

        Console.WriteLine("== 精选 stream through one embedded player");
        var cursor = new SelectedFeedCursor();
        var page = client.Home.GetSelectedAsync(cursor, ct).GetAwaiter().GetResult();
        Check(page.Items.Count > 0, $"the stream returned {page.Items.Count} playable entries");
        if (page.Items.Count == 0)
        {
            return 1;
        }

        nint window = 0;
        using var created = new ManualResetEventSlim();
        var pump = new Thread(() =>
        {
            // mpv's own window is a child of this one and belongs to mpv's thread; the owner answers messages.
            window = CreateWindowExW(0, "STATIC", null, 0x80000000, 0, 0, 1280, 720, 0, 0, 0, 0);
            created.Set();
            while (GetMessageW(out var message, 0, 0, 0) > 0)
            {
                DispatchMessageW(in message);
            }
        }) { IsBackground = true };
        pump.Start();
        created.Wait(ct);

        using var mpv = MpvPlayer.Create(window, [new("ao", "null"), .. PageOptions]);
        mpv.SetHttpHeaders(client.Options.UserAgent, Referer);
        var restarted = new AutoResetEvent(false);
        mpv.PlaybackRestarted += () => restarted.Set();
        mpv.LogMessage += (prefix, text) => Console.WriteLine($"    mpv {prefix}: {text}");

        foreach (var card in page.Items.Take(count))
        {
            var play = client.Player.GetPlayUrlAsync(
                new PlayUrlRequest { Bvid = card.Bvid, Cid = card.Cid, Quality = VideoQuality.P720, TryLook = true }, ct).GetAwaiter().GetResult();
            var video = play.Videos.Where(v => v.CodecId == VideoCodec.Avc && v.Id <= VideoQuality.P720).MaxBy(v => v.Id)
                ?? play.Videos.MinBy(v => v.Bandwidth);
            var audio = play.Audios.MaxBy(a => a.Bandwidth);
            if (video is null)
            {
                Check(false, $"{card.Bvid} has a DASH video stream (format {play.Format})");
                continue;
            }

            var started = Stopwatch.GetTimestamp();
            restarted.Reset();
            mpv.Load(new MediaSource(video.BaseUrl, audio?.BaseUrl, 0, card.Title));
            var first = restarted.WaitOne(TimeSpan.FromSeconds(20));
            Check(first, $"{card.Bvid} first frame after {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms ({video.Id} {video.Codecs} {video.Width}x{video.Height})");
            if (!first)
            {
                continue;
            }
            Thread.Sleep(1500);
            var playing = mpv.GetPropertyDouble("time-pos") ?? 0;
            Check(playing > 0.5, $"{card.Bvid} plays on (time-pos {playing:0.00})");
        }

        Console.WriteLine("== Pause and resume");
        mpv.Pause();
        Thread.Sleep(300);
        var held = mpv.GetPropertyDouble("time-pos") ?? -1;
        Thread.Sleep(1000);
        var stillHeld = mpv.GetPropertyDouble("time-pos") ?? -2;
        Check(Math.Abs(held - stillHeld) < 0.05, $"pause holds the position ({held:0.00} -> {stillHeld:0.00})");
        mpv.Play();
        Thread.Sleep(1000);
        Check((mpv.GetPropertyDouble("time-pos") ?? 0) > stillHeld + 0.5, "playback resumes");

        Console.WriteLine("== Start position");
        var longest = page.Items.MaxBy(c => c.DurationSeconds)!;
        if (longest.DurationSeconds < 60)
        {
            Console.WriteLine("  (skipped: no entry of a minute or longer)");
        }
        else
        {
            var play = client.Player.GetPlayUrlAsync(
                new PlayUrlRequest { Bvid = longest.Bvid, Cid = longest.Cid, Quality = VideoQuality.P480, TryLook = true }, ct).GetAwaiter().GetResult();
            var video = play.Videos.Where(v => v.CodecId == VideoCodec.Avc).MinBy(v => v.Bandwidth) ?? play.Videos.MinBy(v => v.Bandwidth);
            if (video is not null)
            {
                restarted.Reset();
                mpv.Load(new MediaSource(video.BaseUrl, play.Audios.MaxBy(a => a.Bandwidth)?.BaseUrl, 30, longest.Title));
                var first = restarted.WaitOne(TimeSpan.FromSeconds(20));
                var at = mpv.GetPropertyDouble("time-pos") ?? 0;
                Check(first && at >= 29 && at < 40, $"{longest.Bvid} loaded at 30 s starts at {at:0.00} s");
            }
        }

        mpv.Stop();
        Console.WriteLine();
        Console.WriteLine(failures == 0 ? "ALL CHECKS PASSED" : $"{failures} CHECK(S) FAILED");
        return failures == 0 ? 0 : 1;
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
