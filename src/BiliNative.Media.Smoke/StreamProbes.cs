using System.Globalization;
using BiliNative.Network;
using BiliNative.Network.Models;
using BiliNative.Network.Session;

namespace BiliNative.Media.Smoke;

/// <summary>
/// Headless libmpv playback of a free PGC episode's DASH streams (<c>pgc-probe</c>) and of a public live room's
/// FLV / HLS streams (<c>live-probe</c>), anonymous, with no video or audio output. Each probe first checks which
/// request headers the CDN requires, then plays the stream for a few seconds and samples the clocks.
/// Usage: BiliNative.Media.Smoke pgc-probe [--episode ep_id] [--seconds n]
///        BiliNative.Media.Smoke live-probe [--room id] [--seconds n]
/// </summary>
internal static class StreamProbes
{
    // 凡人修仙传 第1话: free and licensed outside mainland China.
    private const long DefaultEpisodeId = 733316;
    private const string Referer = "https://www.bilibili.com/";
    private const string LiveReferer = "https://live.bilibili.com/";

    /// <summary>Network options of the app's player (MpvPlayer defaults).</summary>
    private static readonly KeyValuePair<string, string>[] VodOptions =
    [
        new("cache", "yes"),
        new("demuxer-max-bytes", "256MiB"),
        new("demuxer-max-back-bytes", "128MiB"),
        new("demuxer-readahead-secs", "60"),
        new("cache-pause-wait", "1"),
        new("network-timeout", "15"),
        new("stream-lavf-o", "reconnect=1,reconnect_streamed=1,reconnect_on_network_error=1,reconnect_delay_max=4"),
    ];

    /// <summary>
    /// Proposed live options: a small forward buffer (live data arrives in real time, so anything buffered is
    /// added latency), no back buffer, a short probe and immediate start, reconnects on dropped connections.
    /// </summary>
    private static readonly KeyValuePair<string, string>[] LiveOptions =
    [
        new("cache", "yes"),
        new("demuxer-max-bytes", "32MiB"),
        new("demuxer-max-back-bytes", "0"),
        new("demuxer-readahead-secs", "5"),
        new("cache-pause-initial", "no"),
        new("cache-pause-wait", "1"),
        new("demuxer-lavf-analyzeduration", "0.5"),
        new("demuxer-lavf-o", "fflags=+nobuffer"),
        new("network-timeout", "10"),
        new("stream-lavf-o", "reconnect=1,reconnect_streamed=1,reconnect_on_network_error=1,reconnect_delay_max=4"),
    ];

    private static int s_failures;

    public static async Task<int> RunPgcAsync(string[] args)
    {
        var episodeId = LongArg(args, "--episode") ?? DefaultEpisodeId;
        var seconds = LongArg(args, "--seconds") ?? 8;
        using var client = new BiliClient(new BiliClientOptions(), new InMemoryDeviceIdentityStore());
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));

        Console.WriteLine($"== PGC episode ep{episodeId} (anonymous)");
        var play = await client.Pgc.GetPlayUrlAsync(new PgcPlayUrlRequest { EpisodeId = episodeId }, cts.Token);
        var stream = play.Stream;
        var video = stream.Videos.Where(v => v.CodecId == VideoCodec.Avc).MaxBy(v => v.Id) ?? stream.Videos.MaxBy(v => v.Id);
        var audio = stream.Audios.MaxBy(a => a.Bandwidth);
        Console.WriteLine($"  ss{play.SeasonId} av{play.Aid} cid {play.Cid} preview {play.IsPreview}; dash {stream.IsDash}; video {video?.Id}/{video?.Codecs} {video?.Width}x{video?.Height}; audio {audio?.Id}/{audio?.Codecs}");
        if (video is null || audio is null)
        {
            Console.WriteLine("  [FAIL] no DASH video and audio");
            return 1;
        }

        Console.WriteLine();
        Console.WriteLine("== Request headers the CDN requires (ranged GET of the first KiB of the video)");
        await HeaderCheckAsync(client, video.BaseUrl, Referer, ranged: true, cts.Token);

        Console.WriteLine();
        Console.WriteLine($"== libmpv: DASH video + external audio, app network options, {seconds} s");
        var report = MpvProbe.RunStream(video.BaseUrl, audio.BaseUrl, client.Options.UserAgent, Referer, VodOptions, seconds);
        PrintReport(report, VodOptions);
        Verify(report, expectWidth: video.Width, minAdvance: seconds * 0.6);
        return Finish();
    }

    public static async Task<int> RunLiveAsync(string[] args)
    {
        var seconds = LongArg(args, "--seconds") ?? 10;
        using var client = new BiliClient(new BiliClientOptions(), new InMemoryDeviceIdentityStore());
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));

        var roomId = LongArg(args, "--room");
        if (roomId is null)
        {
            var page = await client.Live.GetRoomsAsync(0, 0, 1, 30, cts.Token);
            roomId = (page.Rooms.MaxBy(r => r.Online) ?? throw new InvalidOperationException("No live room listed.")).RoomId;
        }

        Console.WriteLine($"== Live room {roomId} (anonymous)");
        var play = await client.Live.GetPlayInfoAsync(new LivePlayRequest { RoomId = roomId.Value }, cts.Token);
        Console.WriteLine($"  status {play.Status}, {play.Streams.Count} streams, expires {play.ExpiresAt:u}");
        if (play.Status != LiveStatus.Live || play.Streams.Count == 0)
        {
            Console.WriteLine("  [FAIL] the room is not broadcasting");
            return 1;
        }

        var cases = new (string Name, LiveStream? Stream)[]
        {
            ("HTTP-FLV / AVC", play.Find(LiveStreamProtocol.HttpStream, LiveStreamFormat.Flv, LiveStreamCodec.Avc)),
            ("HLS fMP4 / AVC", play.Find(LiveStreamProtocol.HttpHls, LiveStreamFormat.Fmp4, LiveStreamCodec.Avc)),
            ("HLS TS / AVC", play.Find(LiveStreamProtocol.HttpHls, LiveStreamFormat.Ts, LiveStreamCodec.Avc)),
        };

        var flv = cases[0].Stream ?? play.Streams[0];
        Console.WriteLine();
        Console.WriteLine($"== Request headers the CDN requires ({flv.Protocol} {flv.Format}, response headers only)");
        await HeaderCheckAsync(client, flv.Lines[0].Url, LiveReferer, ranged: false, cts.Token);

        foreach (var (name, stream) in cases)
        {
            Console.WriteLine();
            if (stream is null)
            {
                Console.WriteLine($"== {name}: not offered by this room");
                continue;
            }
            Console.WriteLine($"== libmpv: {name} qn {stream.CurrentQn} via {new Uri(stream.Lines[0].Url).Host}, live options, {seconds} s");
            var report = MpvProbe.RunStream(stream.Lines[0].Url, null, client.Options.UserAgent, LiveReferer, LiveOptions, seconds);
            PrintReport(report, LiveOptions);
            Verify(report, expectWidth: 0, minAdvance: seconds * 0.6);
        }

        if (cases[0].Stream is { } flvStream)
        {
            Console.WriteLine();
            Console.WriteLine($"== libmpv: HTTP-FLV / AVC with the app's on-demand options, {seconds} s (buffer comparison)");
            var report = MpvProbe.RunStream(flvStream.Lines[0].Url, null, client.Options.UserAgent, LiveReferer, VodOptions, seconds);
            PrintReport(report, null);
            Verify(report, expectWidth: 0, minAdvance: seconds * 0.6);
        }

        return Finish();
    }

    private static async Task HeaderCheckAsync(BiliClient client, string url, string referer, bool ranged, CancellationToken ct)
    {
        // A bare HttpClient, so that only the headers listed are sent.
        using var http = new HttpClient();
        foreach (var (label, userAgent, withReferer) in new[]
                 {
                     ("UA + Referer", client.Options.UserAgent, true),
                     ("UA only", client.Options.UserAgent, false),
                     ("Referer only", (string?)null, true),
                     ("neither", null, false),
                 })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (userAgent is not null)
            {
                request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
            }
            if (withReferer)
            {
                request.Headers.Referrer = new Uri(referer);
            }
            if (ranged)
            {
                request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 1023);
            }
            try
            {
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                Console.WriteLine($"  {label,-13}: HTTP {(int)response.StatusCode} {response.Content.Headers.ContentType?.MediaType}");
            }
            catch (HttpRequestException ex)
            {
                Console.WriteLine($"  {label,-13}: {ex.Message}");
            }
        }
    }

    private static void PrintReport(MpvStreamReport report, IReadOnlyList<KeyValuePair<string, string>>? options)
    {
        if (options is not null)
        {
            Console.WriteLine($"  options: {string.Join(' ', options.Select(o => $"{o.Key}={o.Value}"))}");
        }
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  loaded {report.Loaded}, first frame after {report.FirstFrameSeconds:0.00} s; tracks {string.Join(", ", report.Tracks)}"));
        Console.WriteLine($"  video {report.VideoParams}; audio {report.AudioParams}");
        foreach (var s in report.Samples)
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  t+{s.Elapsed,5:0.0}s  pos {s.TimePos,8:0.00}  audio {s.AudioPts,8:0.00}  vf-fps {s.VideoFps,6:0.0}  cache-ahead {s.CacheAhead,6:0.00}{(s.PausedForCache ? "  (buffering)" : string.Empty)}"));
        }
        foreach (var line in report.Errors.Concat(report.Warnings).Distinct().Take(8))
        {
            Console.WriteLine($"  mpv: {line}");
        }
    }

    private static void Verify(MpvStreamReport report, int expectWidth, double minAdvance)
    {
        var positions = report.Samples.Where(s => s.TimePos is not null).Select(s => s.TimePos!.Value).ToList();
        var audio = report.Samples.Where(s => s.AudioPts is not null).Select(s => s.AudioPts!.Value).ToList();
        var advance = positions.Count >= 2 ? positions[^1] - positions[0] : 0;
        var audioAdvance = audio.Count >= 2 ? audio[^1] - audio[0] : 0;
        Check(report.Loaded && report.FirstFrameSeconds is not null, "the stream opened and playback started");
        Check(report.Samples.Any(s => s.VideoFps is > 0), "decoded video frames flow");
        Check(audioAdvance >= minAdvance, string.Create(CultureInfo.InvariantCulture, $"the audio clock advanced {audioAdvance:0.0} s"));
        Check(advance >= minAdvance, string.Create(CultureInfo.InvariantCulture, $"the playback position advanced {advance:0.0} s"));
        if (expectWidth > 0)
        {
            Check(report.VideoParams?.StartsWith(expectWidth.ToString(CultureInfo.InvariantCulture) + "x", StringComparison.Ordinal) == true, $"the picture is {expectWidth} wide");
        }
        Check(report.Errors.Count == 0, $"mpv logged no errors ({report.Errors.Count})");
    }

    private static void Check(bool condition, string name)
    {
        Console.WriteLine($"  [{(condition ? "ok" : "FAIL")}] {name}");
        if (!condition)
        {
            s_failures++;
        }
    }

    private static int Finish()
    {
        Console.WriteLine();
        Console.WriteLine(s_failures == 0 ? "ALL CHECKS PASSED" : $"{s_failures} CHECK(S) FAILED");
        return s_failures == 0 ? 0 : 1;
    }

    private static long? LongArg(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length && long.TryParse(args[index + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
    }
}
