using System.Globalization;
using System.Net;
using System.Text;
using BiliNative.Cdn.Smoke;
using BiliNative.Network;
using BiliNative.Network.Cdn;
using BiliNative.Network.Models;
using BiliNative.Network.Session;

// CDN optimizer smoke test: offline rule checks, then one live run against a real playurl (anonymous).
// Usage: BiliNative.Cdn.Smoke [--offline] [--bvid <BV id>] [--store <device.json path>]
// Live traffic: about 8 x 128 KB at cold start, one two-stage benchmark (~2 MB + 3 x 1 MB), two 1 KB checks.

Console.OutputEncoding = Encoding.UTF8;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

var offlineOnly = args.Contains("--offline");
var bvid = "BV1rp4y1e745";
var storePath = JsonFileDeviceIdentityStore.DefaultFilePath;
for (var i = 0; i < args.Length - 1; i++)
{
    switch (args[i])
    {
        case "--bvid":
            bvid = args[i + 1];
            break;
        case "--store":
            storePath = args[i + 1];
            break;
    }
}

var failures = OfflineChecks.Run();
if (!offlineOnly)
{
    failures += await LiveAsync(bvid, storePath);
}

Console.WriteLine();
Console.WriteLine(failures == 0 ? "ALL CHECKS PASSED" : $"{failures} CHECK(S) FAILED");
return failures == 0 ? 0 : 1;

static async Task<int> LiveAsync(string bvid, string storePath)
{
    var failures = 0;
    void Check(bool condition, string name)
    {
        if (!condition)
        {
            failures++;
        }

        Console.WriteLine($"  [{(condition ? "ok" : "FAIL")}] {name}");
    }

    using var client = new BiliClient(new BiliClientOptions(), new JsonFileDeviceIdentityStore(storePath));
    using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
    var ct = cts.Token;

    Console.WriteLine();
    Console.WriteLine($"== Live: play URL of {bvid} (anonymous, try_look=1)");
    var detail = await client.Video.GetDetailAsync(bvid, ct);
    var play = await client.Player.GetPlayUrlAsync(new PlayUrlRequest { Bvid = detail.Bvid, Cid = detail.Cid, TryLook = true }, ct);
    if (play.Videos.Count == 0)
    {
        Console.WriteLine($"  no DASH streams (format {play.Format}, {play.ProgressiveSegments.Count} durl segments); node selection applies to DASH only");
        return failures;
    }

    var video = play.Videos.FirstOrDefault(v => v.Id == play.Quality) ?? play.Videos[0];
    var audio = play.Audios.MaxBy(a => a.Bandwidth);
    Console.WriteLine($"  \"{Short(detail.Title, 30)}\" qn {play.Quality}; video {video.Id} {video.Codecs} {video.Width}x{video.Height} {video.Bandwidth / 1000} kbps; audio {audio?.Id}");
    foreach (var url in video.AllUrls)
    {
        Console.WriteLine($"  issued video URL host: {HostAndPort(url)}");
    }

    var log = new List<string>();
    var optimizer = new CdnOptimizer(client, new CdnOptions { Log = log.Add }, new InMemoryCdnResultStore());

    Console.WriteLine();
    Console.WriteLine("== Live: cold start (no cached result)");
    using var session = await optimizer.PrepareAsync(video, audio, play, ct);
    Console.WriteLine($"  decision {session.Decision} -> {session.Current.Host} in {session.PrepareElapsed.TotalMilliseconds:F0} ms (budget {optimizer.Options.StartupProbeBudget.TotalMilliseconds:F0} ms)");
    Check(session.PrepareElapsed < optimizer.Options.StartupProbeBudget + TimeSpan.FromMilliseconds(300), "cold start stays inside the startup budget");
    await session.StartupProbesCompletion.WaitAsync(ct);
    PrintTable(session);

    Console.WriteLine();
    Console.WriteLine("== Live: full two-stage benchmark (as run once playback is buffered)");
    var refresh = await session.RefreshAsync(cancellationToken: ct);
    Console.WriteLine($"  recommended {refresh.Recommended.Host} ({refresh.Recommended.Benchmark?.Stage} {refresh.Recommended.Benchmark?.Mbps:F1} Mbps); current stays {session.Current.Host}");
    PrintTable(session);
    var best = await optimizer.GetAutoBestAsync(ct);
    Check(best is not null, $"automatic choice stored ({best?.Host}, {best?.Stage}, {best?.Mbps:F1} Mbps)");

    Console.WriteLine();
    Console.WriteLine("== Live: next playback (cached)");
    using var next = await optimizer.PrepareAsync(video, audio, play, ct);
    Console.WriteLine($"  decision {next.Decision} -> {next.Current.Host} in {next.PrepareElapsed.TotalMilliseconds:F2} ms");
    Check(next.Decision is CdnDecision.Cached or CdnDecision.CachedStale && next.PrepareElapsed < TimeSpan.FromMilliseconds(50), "cached host is used without probing");
    Console.WriteLine($"  fallbacks: {string.Join(" > ", next.FallbackHosts)}");

    async Task VerifyAsync(string label, CdnRoute route)
    {
        Console.WriteLine($"  {label}: {route.Host} (rewritten {route.Rewritten}, audio on origin {route.AudioOnOrigin})");
        Console.WriteLine($"    video {Redact(route.VideoUrl)}");
        if (route.Rewritten)
        {
            var issued = video.AllUrls.FirstOrDefault(u => CdnUrl.TryReplaceHost(u, route.Host, out var r) && r == route.VideoUrl);
            Check(issued is not null && QueryOf(issued) == QueryOf(route.VideoUrl), "    host-swapped video URL keeps the issued signed query");
        }

        var prober = optimizer.CreateProber(optimizer.Options);
        foreach (var (name, url) in new[] { ("video", route.VideoUrl), ("audio", route.AudioUrl) })
        {
            if (url is null)
            {
                continue;
            }

            using var request = prober.CreateRequest(url, new ByteRange(0, 1023));
            using var response = await client.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var body = await response.Content.ReadAsByteArrayAsync(ct);
            Check(response.StatusCode == HttpStatusCode.PartialContent && body.Length == 1024,
                $"    {name}: HTTP {(int)response.StatusCode} {response.Content.Headers.ContentType?.MediaType} {body.Length} bytes, Content-Range {response.Content.Headers.ContentRange}");
        }
    }

    Console.WriteLine();
    Console.WriteLine("== Live: final URLs serve a small range");
    await VerifyAsync("chosen route", next.Current);
    var swapped = new[] { session.Current }.Concat(session.FallbackRoutes).FirstOrDefault(r => r.Rewritten && r.Benchmark is { Ok: true });
    Check(swapped is not null, "a host-swapped route was measured");
    if (swapped is not null)
    {
        await VerifyAsync("best host-swapped route", swapped);
    }

    Console.WriteLine($"  player headers: {string.Join("; ", optimizer.PlayerHeaders.Select(h => $"{h.Key}: {Short(h.Value, 50)}"))}");

    Console.WriteLine();
    Console.WriteLine("== Live: simulated stall (no network)");
    var stall = next.ReportStall();
    Console.WriteLine($"  {stall.Action}: {stall.FromHost} -> {stall.Route?.Host ?? "-"}{(stall.RetryBenchmark ? " (re-benchmark)" : string.Empty)}");
    Check(stall.Action == CdnStallAction.Switched, "stall on a cached route rotates to the next host measured healthy");

    Console.WriteLine();
    foreach (var line in log)
    {
        Console.WriteLine($"  [log] {line}");
    }

    return failures;
}

static void PrintTable(CdnPlaybackSession session)
{
    var results = session.Results.ToDictionary(r => r.Host);
    Console.WriteLine($"  {"host",-46} {"source",-8} {"kind",-10} {"S1 Mbps",8} {"S1 TTFB",8} {"S2 Mbps",8} {"S2 TTFB",8}  note");
    foreach (var candidate in session.Candidates)
    {
        results.TryGetValue(candidate.Host, out var r);
        var s1Mbps = r is null ? null : r.Stage == CdnBenchmarkStage.Quick ? (double?)r.Mbps : r.QuickMbps;
        var s1Ttfb = r is null ? null : r.Stage == CdnBenchmarkStage.Quick ? (double?)r.TtfbMs : r.QuickTtfbMs;
        var s2 = r?.Stage == CdnBenchmarkStage.Sustained ? r : null;
        var note = candidate.ExcludedReason is { } reason
            ? $"excluded: {reason}"
            : r is null ? "not probed (outside the 8-host window)" : r.Ok ? (r.IssuedUrl ? "issued URL" : "host-swapped") : $"failed: {r.Error}";
        if (candidate.Host == session.Current.Host)
        {
            note += "  <= current";
        }

        Console.WriteLine($"  {candidate.Host,-46} {candidate.Source,-8} {candidate.Kind,-10} {Num(r?.Ok == true || r?.Stage == CdnBenchmarkStage.Sustained ? s1Mbps : null),8} {Num(s1Ttfb),8} {Num(s2?.Ok == true ? s2.Mbps : null),8} {Num(s2?.TtfbMs),8}  {note}");
    }
}

static string Num(double? value) => value is { } v ? v.ToString("F1", CultureInfo.InvariantCulture) : "-";

static string Short(string? value, int max) =>
    string.IsNullOrEmpty(value) ? string.Empty : value.Length <= max ? value : value[..max] + "…";

static string HostAndPort(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? (u.IsDefaultPort ? u.IdnHost : $"{u.IdnHost}:{u.Port}") : url;

static string QueryOf(string url) => url[url.IndexOf('?', StringComparison.Ordinal)..];

// Signed parameters are cut so the log does not carry a replayable URL.
static string Redact(string? url) => url is null ? "-" : Short(url, url.IndexOf('?', StringComparison.Ordinal) + 40);
