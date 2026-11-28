using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using BiliNative.Download;
using BiliNative.Download.Internal;
using BiliNative.Network;
using BiliNative.Network.Cdn;
using BiliNative.Network.Models;
using BiliNative.Network.Session;

// Headless live smoke test of BiliNative.Download against the public bilibili CDN (anonymous).
// Usage: BiliNative.Download.Smoke <scratch dir> <scenario> [args]
//   probe                         list stream sizes of the test video and find a multi-part video
//   run <tests> [multiBvid]       run tests by number, e.g. "1,2,3,5,7,8,9"
//   kill                          test 6 (spawns this program as a child and kills it mid-transfer)
//   names                         offline checks of export file names
//   child <dir> <bvid> <cid> <qn> child process of test 6

Console.OutputEncoding = Encoding.UTF8;
if (args.Length < 2)
{
    Console.WriteLine("usage: BiliNative.Download.Smoke <scratch dir> <probe|run|kill|child> [args]");
    return 2;
}

var smoke = new Smoke(args[0]);
try
{
    return args[1] switch
    {
        "probe" => await smoke.ProbeAsync(),
        "run" => await smoke.RunAsync(args.Length > 2 ? args[2] : "1,2,3,5,7,8,9", args.Length > 3 ? args[3] : null),
        "kill" => await smoke.KillTestAsync(),
        "names" => smoke.NamesTest(),
        "child" => await smoke.ChildAsync(args[2], args[3], long.Parse(args[4]), int.Parse(args[5])),
        _ => 2,
    };
}
finally
{
    smoke.Dispose();
}

internal sealed class Smoke : IDisposable
{
    public const string TestBvid = "BV1rp4y1e745";
    public const long TestCid = 244954665;

    private readonly string _root;
    private readonly BiliClient _client;
    private readonly CdnOptimizer _cdn;
    private readonly List<string> _log = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private int _failures;

    public Smoke(string root)
    {
        _root = Path.GetFullPath(root);
        Directory.CreateDirectory(_root);
        _client = new BiliClient(new BiliClientOptions(), new JsonFileDeviceIdentityStore(Path.Combine(_root, "device.json")));
        _cdn = new CdnOptimizer(_client, new CdnOptions { Log = Log }, new JsonFileCdnResultStore(Path.Combine(_root, "cdn.json")));
    }

    public void Dispose() => _client.Dispose();

    public void Log(string message)
    {
        var line = $"[{_clock.Elapsed.TotalSeconds,7:F1}] {message}";
        lock (_log)
        {
            _log.Add(line);
        }

        Console.WriteLine("  " + line);
    }

    // ---------------------------------------------------------------- probe

    public async Task<int> ProbeAsync()
    {
        var detail = await _client.Video.GetDetailAsync(TestBvid);
        Console.WriteLine($"{detail.Bvid} '{detail.Title}' by {detail.Owner.Name}, {detail.Pages.Count} parts, {detail.DurationSeconds} s, cid {detail.Cid}");
        var play = await _client.Player.GetPlayUrlAsync(new PlayUrlRequest { Bvid = TestBvid, Cid = TestCid, TryLook = true });
        foreach (var v in play.Videos)
        {
            Console.WriteLine($"  video qn {v.Id} codec {v.CodecId} {v.Width}x{v.Height} {v.Bandwidth / 1000} kbps ~{v.Bandwidth / 8.0 * detail.DurationSeconds / 1e6:F1} MB");
        }

        foreach (var a in play.Audios)
        {
            Console.WriteLine($"  audio {a.Id} {a.Bandwidth / 1000} kbps ~{a.Bandwidth / 8.0 * detail.DurationSeconds / 1e6:F1} MB");
        }

        Console.WriteLine($"  expires {play.ExpiresAt:u}");

        var seen = new HashSet<string>();
        var candidates = detail.Related.Select(r => r.Bvid).ToList();
        var feed = await _client.Home.GetRecommendAsync(new HomeFeedCursor());
        candidates.AddRange(feed.Items.Select(i => i.Bvid));
        foreach (var bvid in candidates.Where(seen.Add).Take(40))
        {
            try
            {
                var d = await _client.Video.GetDetailAsync(bvid);
                if (d.Pages.Count > 1)
                {
                    Console.WriteLine($"MULTI {d.Bvid} '{d.Title}' {d.Pages.Count} parts: " + string.Join("; ", d.Pages.Take(4).Select(p => $"P{p.Page} '{p.Title}' {p.DurationSeconds}s cid {p.Cid}")));
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  {bvid}: {ex.GetType().Name}");
            }
        }

        return 0;
    }

    // ---------------------------------------------------------------- shared helpers

    private string Dir(string name) => Path.Combine(_root, name);

    private DownloadManager CreateManager(string name, AudioExportFormat format = AudioExportFormat.M4a, MediaTransport transport = MediaTransport.Dedicated)
    {
        var dir = Dir(name);
        Directory.CreateDirectory(dir);
        return new DownloadManager(_client, _cdn, new DownloadManagerOptions
        {
            IndexPath = Path.Combine(dir, "index.json"),
            OutputDirectory = () => Path.Combine(dir, "out"),
            AudioFormat = () => format,
            Log = Log,
        })
        {
            Transport = transport,
        };
    }

    private async Task<DownloadRequest> RequestAsync(string bvid, int page, DownloadKind kind, int quality = 80)
    {
        var detail = await _client.Video.GetDetailAsync(bvid);
        var part = detail.Pages.First(p => p.Page == page);
        return new DownloadRequest
        {
            Bvid = detail.Bvid,
            Aid = detail.Aid,
            Cid = part.Cid,
            Page = part.Page,
            PartCount = detail.Pages.Count,
            PartTitle = part.Title,
            Title = detail.Title,
            CoverUrl = detail.CoverUrl,
            OwnerMid = detail.Owner.Mid,
            OwnerName = detail.Owner.Name,
            DurationSeconds = part.DurationSeconds,
            Kind = kind,
            Quality = quality,
        };
    }

    /// <summary>Waits until the job reaches a state accepted by <paramref name="done"/>.</summary>
    private static async Task<DownloadJob> WaitAsync(DownloadManager manager, long id, Func<DownloadJob, bool> done, TimeSpan timeout, Action<DownloadJob>? onChange = null)
    {
        var tcs = new TaskCompletionSource<DownloadJob>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(object? sender, DownloadJob job)
        {
            if (job.Id != id)
            {
                return;
            }

            onChange?.Invoke(job);
            if (done(job))
            {
                tcs.TrySetResult(job);
            }
        }

        manager.JobChanged += Handler;
        try
        {
            if (manager.Find(id) is { } current && done(current))
            {
                return current;
            }

            using var cts = new CancellationTokenSource(timeout);
            await using var _ = cts.Token.Register(() => tcs.TrySetException(new TimeoutException($"job {id} did not finish in {timeout}")));
            return await tcs.Task;
        }
        finally
        {
            manager.JobChanged -= Handler;
        }
    }

    private static bool Settled(DownloadJob job) => job.State is DownloadState.Completed or DownloadState.Error or DownloadState.Damaged;

    private static string Describe(string path) => $"{Path.GetFileName(path)} {new FileInfo(path).Length:N0} B";

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream))[..16];
    }

    private void Check(bool condition, string what)
    {
        Console.WriteLine($"  {(condition ? "PASS" : "FAIL")}: {what}");
        if (!condition)
        {
            _failures++;
        }
    }

    private bool MediaImplemented()
    {
        try
        {
            BiliNative.Media.Mp4Remuxer.RemuxAsync([], Path.Combine(_root, "media-probe.mp4"), BiliNative.Media.Mp4Brand.Video).GetAwaiter().GetResult();
            return true;
        }
        catch (NotImplementedException)
        {
            return false;
        }
        catch (Exception)
        {
            return true;
        }
    }

    private static async Task<TimeSpan?> DurationAsync(string path, bool video)
    {
        var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
        return video
            ? (await file.Properties.GetVideoPropertiesAsync()).Duration
            : (await file.Properties.GetMusicPropertiesAsync()).Duration;
    }

    /// <summary>Checks a finished export job, or the transferred temp files when the Media layer is still a stub.</summary>
    private async Task VerifyExportAsync(DownloadJob job, string expectedExtension, bool video, IReadOnlyList<string> transferred)
    {
        Console.WriteLine($"  state {job.State}{(job.Error is null ? string.Empty : $" '{job.Error}'")}, {job.LoadedBytes:N0}/{job.TotalBytes:N0} bytes, qn {job.ActualQuality}");
        Check(transferred.Count > 0, $"transfer produced {string.Join(", ", transferred)}");
        if (job.State != DownloadState.Completed)
        {
            Check(job.Error == "转码失败" && !MediaImplemented(), "export not available yet (Media stub) -> 转码失败, temps kept");
            Check(Directory.Exists(Path.Combine(job.OutputDirectory, ".downloading", job.Id.ToString())), "temp files kept for a later export retry");
            return;
        }

        var path = job.OutputPath!;
        var size = new FileInfo(path).Length;
        Check(Path.GetExtension(path) == expectedExtension && size > 100_000, $"export {path} ({size:N0} B)");
        var duration = await DurationAsync(path, video);
        Check(duration is { } d && Math.Abs(d.TotalSeconds - job.Request.DurationSeconds) <= 2, $"duration {duration} vs part {job.Request.DurationSeconds} s");
        Check(!Directory.Exists(Path.Combine(job.OutputDirectory, ".downloading")), ".downloading removed");
    }

    // ---------------------------------------------------------------- tests

    public async Task<int> RunAsync(string tests, string? multiBvid)
    {
        var selected = tests.Split(',').Select(int.Parse).ToHashSet();
        Console.WriteLine($"media layer implemented: {MediaImplemented()}");
        string? referenceHash = null;

        async Task<(DownloadJob Job, List<string> Files, Dictionary<string, string> Hashes, TransferStats? Stats)> DownloadOnceAsync(
            string name, DownloadRequest request, AudioExportFormat format = AudioExportFormat.M4a, MediaTransport transport = MediaTransport.Dedicated, Action<DownloadManager, DownloadJob>? onChange = null)
        {
            Console.WriteLine($"-- {name}: {request.Bvid} P{request.Page} {request.Kind} qn {request.Quality} via {transport}");
            var files = new List<string>();
            var hashes = new Dictionary<string, string>();
            TransferStats? stats = null;
            await using var manager = CreateManager(name, format, transport);
            manager.TransferCompletedHook = (_, paths) =>
            {
                files.AddRange(paths.Select(Describe));
                foreach (var p in paths)
                {
                    hashes[Path.GetFileName(p)] = Sha256(p);
                }
            };
            manager.TransferStatsHook = s => stats = s;
            await manager.InitializeAsync();
            var job = manager.Enqueue([request]).Single();
            var final = await WaitAsync(manager, job.Id, Settled, TimeSpan.FromMinutes(10), j => onChange?.Invoke(manager, j));
            return (final, files, hashes, stats);
        }

        var audioRequest = await RequestAsync(TestBvid, 1, DownloadKind.AudioOnly);
        var videoRequest = await RequestAsync(TestBvid, 1, DownloadKind.Video, VideoQuality.P480);

        if (selected.Contains(1))
        {
            Console.WriteLine("== 1 audio-only -> M4A");
            var r = await DownloadOnceAsync("t1", audioRequest);
            await VerifyExportAsync(r.Job, ".m4a", false, r.Files);
        }

        if (selected.Contains(2))
        {
            Console.WriteLine("== 2 audio-only -> MP3");
            var r = await DownloadOnceAsync("t2", audioRequest, AudioExportFormat.Mp3);
            Check(r.Job.AudioFormat == AudioExportFormat.Mp3, "job captured AudioFormat Mp3 at creation");
            await VerifyExportAsync(r.Job, ".mp3", false, r.Files);
        }

        if (selected.Contains(3) || selected.Contains(5) || selected.Contains(7))
        {
            Console.WriteLine("== 3 video qn 32 -> MP4 (also the reference download of tests 5 and 7)");
            var r = await DownloadOnceAsync("t3", videoRequest);
            Check(r.Job.ActualQuality == VideoQuality.P480, $"ActualQuality {r.Job.ActualQuality}");
            referenceHash = string.Join(" ", r.Hashes.OrderBy(h => h.Key).Select(h => $"{h.Key}={h.Value}"));
            Console.WriteLine($"  reference: {referenceHash}");
            if (selected.Contains(3))
            {
                await VerifyExportAsync(r.Job, ".mp4", true, r.Files);
            }
        }

        if (selected.Contains(4))
        {
            Console.WriteLine("== 4 multi-part, two parts audio-only -> folder layout");
            if (multiBvid is null)
            {
                Check(false, "no multi-part bvid given");
            }
            else
            {
                await TestMultiPartAsync(multiBvid);
            }
        }

        if (selected.Contains(5))
        {
            Console.WriteLine("== 5 pause mid-transfer, then Start");
            var paused = false;
            var r = await DownloadOnceAsync("t5", videoRequest, onChange: (manager, job) =>
            {
                if (!paused && job.State == DownloadState.Downloading && job.TotalBytes > 0 && job.LoadedBytes > job.TotalBytes * 0.3)
                {
                    paused = true;
                    Log($"pausing at {job.LoadedBytes:N0}/{job.TotalBytes:N0}");
                    manager.Pause(job.Id);
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(2000);
                        var p = manager.Find(job.Id)!;
                        Log($"paused state {p.State}, {p.LoadedBytes:N0}/{p.TotalBytes:N0}; starting again");
                        manager.Start(job.Id);
                    });
                }
            });
            var hash = string.Join(" ", r.Hashes.OrderBy(h => h.Key).Select(h => $"{h.Key}={h.Value}"));
            Check(paused, "paused mid-transfer");
            Check(r.Stats is { ResumedBytes: > 0 } s && s.FetchedBytes < s.TotalBytes, $"second run resumed {r.Stats?.ResumedBytes:N0} B and fetched {r.Stats?.FetchedBytes:N0} of {r.Stats?.TotalBytes:N0} B");
            Check(hash == referenceHash, $"SHA-256 {hash} == reference");
        }

        if (selected.Contains(7))
        {
            Console.WriteLine("== 7 forced URL expiry mid-transfer");
            var expired = false;
            var r = await DownloadOnceAsync("t7", videoRequest, onChange: (manager, job) =>
            {
                if (!expired && job.LoadedBytes > 0)
                {
                    expired = manager.ExpireUrlsForTest(job.Id);
                    Log($"URLs broken at {job.LoadedBytes:N0}/{job.TotalBytes:N0}: {expired}");
                }
            });
            var hash = string.Join(" ", r.Hashes.OrderBy(h => h.Key).Select(h => $"{h.Key}={h.Value}"));
            bool Logged(string text)
            {
                lock (_log)
                {
                    return _log.Any(l => l.Contains(text));
                }
            }

            Check(expired && Logged("HTTP 403") && Logged("resolving the play URL again"), "403 observed and the play URL re-resolved");
            Check(r.Files.Count > 0 && hash == referenceHash, $"transfer completed, SHA-256 {hash} == reference");
        }

        if (selected.Contains(8))
        {
            Console.WriteLine("== 8 DeleteAsync");
            await TestDeleteAsync(audioRequest);
        }

        if (selected.Contains(9))
        {
            Console.WriteLine("== 9 throughput: dedicated HTTP/1.1 vs shared HTTP/2");
            var results = new List<TransferStats>();
            foreach (var (transport, round) in new[] { (MediaTransport.Shared, 1), (MediaTransport.Dedicated, 1), (MediaTransport.Shared, 2) })
            {
                var r = await DownloadOnceAsync($"t9-{transport}-{round}", videoRequest, transport: transport);
                if (r.Stats is { } s)
                {
                    results.Add(s);
                    Console.WriteLine($"  {transport} round {round}: {s.FetchedBytes / 1e6:F1} MB in {s.Elapsed.TotalSeconds:F1} s = {s.FetchedBytes / 1e6 / s.Elapsed.TotalSeconds:F2} MB/s");
                }
            }

            foreach (var group in results.GroupBy(s => s.Transport))
            {
                var bytes = group.Sum(s => s.FetchedBytes);
                var seconds = group.Sum(s => s.Elapsed.TotalSeconds);
                Console.WriteLine($"  {group.Key}: average {bytes / 1e6 / seconds:F2} MB/s over {group.Count()} runs");
            }
        }

        Console.WriteLine(_failures == 0 ? "ALL CHECKS PASSED" : $"{_failures} CHECK(S) FAILED");
        return _failures == 0 ? 0 : 1;
    }

    private async Task TestMultiPartAsync(string bvid)
    {
        var first = await RequestAsync(bvid, 1, DownloadKind.AudioOnly);
        var second = await RequestAsync(bvid, 2, DownloadKind.AudioOnly);
        var files = new Dictionary<long, List<string>>();
        await using var manager = CreateManager("t4");
        manager.TransferCompletedHook = (id, paths) =>
        {
            lock (files)
            {
                files[id] = [.. paths.Select(Describe)];
            }
        };
        manager.ParallelCount = 2;
        await manager.InitializeAsync();
        var jobs = manager.Enqueue([first, second, first]);
        Check(jobs.Count == 2 && manager.Contains(first.Cid, DownloadKind.AudioOnly) && !manager.Contains(first.Cid, DownloadKind.Video), "duplicate (cid, kind) skipped");
        var done = await Task.WhenAll(jobs.Select(j => WaitAsync(manager, j.Id, Settled, TimeSpan.FromMinutes(10))));
        foreach (var job in done)
        {
            var expected = OutputPaths.Build(job.OutputDirectory, job.Request, ".m4a");
            Console.WriteLine($"  P{job.Request.Page}: expected path {expected}");
            List<string> transferred;
            lock (files)
            {
                transferred = files.GetValueOrDefault(job.Id) ?? [];
            }

            await VerifyExportAsync(job, ".m4a", false, transferred);
            if (job.State == DownloadState.Completed)
            {
                Check(job.OutputPath == expected, $"output path {job.OutputPath}");
            }
        }
    }

    private async Task TestDeleteAsync(DownloadRequest audioRequest)
    {
        // A job deleted mid-transfer without its export: job and temps disappear.
        await using (var manager = CreateManager("t8"))
        {
            await manager.InitializeAsync();
            var job = manager.Enqueue([audioRequest with { Kind = DownloadKind.Video, Quality = VideoQuality.P480 }]).Single();
            var removed = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
            manager.JobRemoved += (_, id) => removed.TrySetResult(id);
            await WaitAsync(manager, job.Id, j => j.LoadedBytes > 0 || Settled(j), TimeSpan.FromMinutes(2));
            var temp = Path.Combine(job.OutputDirectory, ".downloading", job.Id.ToString());
            Check(Directory.Exists(temp) && File.GetAttributes(Path.GetDirectoryName(temp)!).HasFlag(FileAttributes.Hidden), "temp folder exists and .downloading is hidden");
            await manager.DeleteAsync(job.Id, deleteOutput: false);
            Check(await Task.WhenAny(removed.Task, Task.Delay(5000)) == removed.Task && removed.Task.Result == job.Id, "JobRemoved raised");
            Check(manager.Find(job.Id) is null && manager.Jobs.Count == 0, "job removed from the list");
            Check(!Directory.Exists(temp) && !Directory.Exists(Path.GetDirectoryName(temp)), "temp folder and empty .downloading removed");
        }

        await using (var reloaded = CreateManager("t8"))
        {
            await reloaded.InitializeAsync();
            Check(reloaded.Jobs.Count == 0, "deletion persisted in the index");
        }

        // Recycle Bin: a completed job whose export is a 1-byte scratch file, deleted with deleteOutput.
        var dir = Dir("t8-recycle");
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, "BiliNative-recycle-test.txt");
        await File.WriteAllBytesAsync(target, [0x31]);
        var outputDir = dir.Replace("\\", "\\\\");
        var index = $$"""
            { "version": 1, "nextId": 2, "jobs": [ {
              "id": 1, "state": "Completed", "outputDirectory": "{{outputDir}}", "outputPath": "{{target.Replace("\\", "\\\\")}}",
              "order": 1, "finishedBytes": 1, "audioFormat": "M4a",
              "request": { "bvid": "{{TestBvid}}", "cid": 1, "title": "recycle test", "kind": "AudioOnly" } } ] }
            """;
        await File.WriteAllTextAsync(Path.Combine(dir, "index.json"), index);
        await using (var manager = new DownloadManager(_client, _cdn, new DownloadManagerOptions { IndexPath = Path.Combine(dir, "index.json"), OutputDirectory = () => dir, Log = Log }))
        {
            await manager.InitializeAsync();
            Check(manager.Find(1) is { State: DownloadState.Completed }, "crafted completed job loaded");
            await manager.DeleteAsync(1, deleteOutput: true);
            Check(!File.Exists(target) && manager.Jobs.Count == 0, "export moved to the Recycle Bin and job removed");
        }
    }

    // ---------------------------------------------------------------- file names (offline)

    public int NamesTest()
    {
        Console.WriteLine("== file names");
        var dir = Dir("names");
        Directory.CreateDirectory(dir);
        DownloadRequest Request(string title, int parts = 1, string? part = null) =>
            new() { Bvid = "BV1xx411c7mD", Cid = 1, Title = title, PartCount = parts, Page = 3, PartTitle = part };

        var single = OutputPaths.Build(dir, Request("a/b:c*d?\"e<f>g|h. "), ".m4a");
        Check(single == Path.Combine(dir, "a_b_c_d__e_f_g_h.m4a"), $"single part: {Path.GetFileName(single)}");
        var multi = OutputPaths.Build(dir, Request("CON", 2, "aux"), ".mp4");
        Check(multi == Path.Combine(dir, "_CON", "P3 aux.mp4"), $"reserved names: {Path.GetRelativePath(dir, multi)}");
        Check(Path.GetFileName(OutputPaths.Build(dir, Request("nul.txt"), ".mp3")) == "_nul.txt.mp3", "reserved name with extension");
        Check(OutputPaths.Build(dir, Request("  ...  "), ".m4a") == Path.Combine(dir, "BV1xx411c7mD.m4a"), "empty title falls back to the bvid");
        var longPath = OutputPaths.Build(dir, Request(new string('长', 300), 2, new string('分', 300)), ".mp4");
        Check(longPath.Length < 245, $"long titles capped: {longPath.Length} chars");

        var source = Path.Combine(dir, "source.bin");
        var target = OutputPaths.Build(dir, Request("dup"), ".m4a");
        File.WriteAllBytes(target, [1]);
        File.WriteAllBytes(source, [2]);
        var moved = OutputPaths.MoveToUnique(source, target);
        Check(Path.GetFileName(moved) == "dup (2).m4a" && !File.Exists(source), $"existing file -> {Path.GetFileName(moved)}");
        Directory.Delete(dir, recursive: true);
        Console.WriteLine(_failures == 0 ? "ALL CHECKS PASSED" : $"{_failures} CHECK(S) FAILED");
        return _failures == 0 ? 0 : 1;
    }

    // ---------------------------------------------------------------- test 6

    public async Task<int> KillTestAsync()
    {
        Console.WriteLine("== 6 kill the process mid-transfer, then resume");
        var dir = Dir("t6");
        var self = Environment.ProcessPath!;
        var args = $"\"{_root}\" child \"{dir}\" {TestBvid} {TestCid} {VideoQuality.P480}";

        var first = Process.Start(new ProcessStartInfo(self, args) { RedirectStandardOutput = true, UseShellExecute = false, StandardOutputEncoding = Encoding.UTF8 })!;
        var killedAt = 0.0;
        while (await first.StandardOutput.ReadLineAsync() is { } line)
        {
            Console.WriteLine("  child1 " + line);
            if (line.StartsWith("PROGRESS ", StringComparison.Ordinal))
            {
                var parts = line.Split(' ');
                var fraction = double.Parse(parts[1]) / Math.Max(1, double.Parse(parts[2]));
                if (fraction >= 0.4)
                {
                    killedAt = fraction;
                    first.Kill(entireProcessTree: true);
                    break;
                }
            }
        }

        await first.WaitForExitAsync();
        Check(killedAt > 0, $"child killed at {killedAt:P0}");

        var second = Process.Start(new ProcessStartInfo(self, args) { RedirectStandardOutput = true, UseShellExecute = false, StandardOutputEncoding = Encoding.UTF8 })!;
        string? stats = null;
        while (await second.StandardOutput.ReadLineAsync() is { } line)
        {
            if (!line.StartsWith("PROGRESS ", StringComparison.Ordinal))
            {
                Console.WriteLine("  child2 " + line);
            }

            if (line.StartsWith("STATS ", StringComparison.Ordinal))
            {
                stats = line;
            }
        }

        await second.WaitForExitAsync();
        var fields = stats?.Split(' ');
        var fetched = fields is null ? -1 : long.Parse(fields[1]);
        var total = fields is null ? -1 : long.Parse(fields[2]);
        var resumed = fields is null ? -1 : long.Parse(fields[3]);
        Check(fields is not null && resumed > 0 && fetched < total, $"after restart fetched {fetched:N0} of {total:N0} B ({resumed:N0} B taken from persisted blocks)");
        Console.WriteLine(_failures == 0 ? "ALL CHECKS PASSED" : $"{_failures} CHECK(S) FAILED");
        return _failures == 0 ? 0 : 1;
    }

    public async Task<int> ChildAsync(string dir, string bvid, long cid, int quality)
    {
        Directory.CreateDirectory(dir);
        await using var manager = new DownloadManager(_client, _cdn, new DownloadManagerOptions
        {
            IndexPath = Path.Combine(dir, "index.json"),
            OutputDirectory = () => Path.Combine(dir, "out"),
            Log = m => Console.WriteLine(m),
        });
        var transferred = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.TransferStatsHook = s => Console.WriteLine($"STATS {s.FetchedBytes} {s.TotalBytes} {s.ResumedBytes}");
        manager.TransferCompletedHook = (_, paths) =>
        {
            Console.WriteLine("HASH " + string.Join(" ", paths.Select(p => $"{Path.GetFileName(p)}={Sha256(p)}")));
            transferred.TrySetResult();
        };
        manager.JobChanged += (_, job) => Console.WriteLine($"PROGRESS {job.LoadedBytes} {job.TotalBytes} {job.State}");
        await manager.InitializeAsync();
        Console.WriteLine($"jobs after load: {string.Join(", ", manager.Jobs.Select(j => $"{j.Id} {j.State} {j.LoadedBytes}/{j.TotalBytes}"))}");
        if (manager.Jobs.Count == 0)
        {
            var request = await RequestAsync(bvid, 1, DownloadKind.Video, quality);
            manager.Enqueue([request with { Cid = cid }]);
        }

        var id = manager.Jobs[0].Id;
        await Task.WhenAny(transferred.Task, WaitAsync(manager, id, Settled, TimeSpan.FromMinutes(10)));
        await WaitAsync(manager, id, Settled, TimeSpan.FromMinutes(5));
        return 0;
    }
}
