using BiliNative.Network;
using BiliNative.Network.Models;
using BiliNative.Network.Session;
using BiliNative.Subtitles.Audio;

namespace BiliNative.Subtitles.Smoke;

/// <summary>
/// Cuts a 60 s clip from a real Bilibili DASH audio stream (anonymous play URL, range GETs only) and checks the
/// remuxed M4A. The clip stays on this machine; nothing is uploaded.
/// </summary>
internal static class LiveCheck
{
    public static async Task<int> RunAsync(string bvid, string work)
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

        Console.WriteLine();
        Console.WriteLine($"== Live: audio clip from {bvid} (anonymous, read-only)");
        using var client = new BiliClient(new BiliClientOptions(), new JsonFileDeviceIdentityStore(Path.Combine(work, "device.json")));
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var detail = await client.Video.GetDetailAsync(bvid, cts.Token);
        var play = await client.Player.GetPlayUrlAsync(new PlayUrlRequest { Bvid = detail.Bvid, Cid = detail.Cid, TryLook = true }, cts.Token);
        var audio = play.Audios.Where(a => a.Codecs.StartsWith("mp4a", StringComparison.Ordinal)).MinBy(a => a.Bandwidth);
        Check(audio is { Initialization: not null, IndexRange: not null }, $"AAC audio with init and index ranges ({audio?.Id} {audio?.Codecs} init {audio?.Initialization} sidx {audio?.IndexRange})");
        if (audio is not { Initialization: { } init, IndexRange: { } index })
        {
            return failures;
        }

        using var http = new HttpClient();
        var headers = new[]
        {
            new KeyValuePair<string, string>("User-Agent", client.Options.UserAgent),
            new KeyValuePair<string, string>("Referer", "https://www.bilibili.com/"),
        };
        var source = new DashAudioClipSource(http, new DashAudioStream([.. audio.AllUrls], (init.Start, init.End), (index.Start, index.End)), headers, Path.Combine(work, "live"));
        var started = Environment.TickCount64;
        var clip = await source.GetClipAsync(30, 90, cts.Token);
        var elapsed = Environment.TickCount64 - started;
        Check(clip is not null, $"clip fetched in {elapsed} ms");
        if (clip is null)
        {
            return failures;
        }

        var facts = Mp4Inspect.Read(clip.Clip.Data);
        Console.WriteLine($"  clip {clip.Start:0.00}-{clip.Start + clip.Clip.Duration:0.00} s, {clip.Clip.Data.Length / 1024} KB, media {facts.Duration:0.00} s, {source.Duration:0} s indexed");
        Check(clip.Start <= 30 && clip.Start + clip.Clip.Duration >= 90, "clip covers 30-90 s");
        Check(facts.MajorBrand == "M4A " && Math.Abs(facts.Duration - clip.Clip.Duration) < 0.2, "remuxed to an M4A of the clip's length");
        Check(!facts.HasEmptyEdit, "no leading empty edit");
        Check(clip.Clip.Data.Length < 25 * 1024 * 1024, "below the 25 MB upload limit of OpenAI-compatible services");

        // A decoder must accept the clip: Media Foundation decodes it while re-encoding it to MP3.
        var m4a = Path.Combine(work, "live-clip.m4a");
        var mp3 = Path.Combine(work, "live-clip.mp3");
        await File.WriteAllBytesAsync(m4a, clip.Clip.Data, cts.Token);
        try
        {
            await BiliNative.Media.AudioTranscoder.ToMp3Async(m4a, mp3, bitrate: 64_000, cancellationToken: cts.Token);
            Check(new FileInfo(mp3).Length > 64_000 / 8 * 50, $"Media Foundation decodes the clip ({new FileInfo(mp3).Length / 1024} KB of MP3)");
        }
        catch (Exception ex) when (ex is BiliNative.Media.MediaFormatException or IOException or System.Runtime.InteropServices.COMException)
        {
            Check(false, "Media Foundation decodes the clip: " + ex.Message);
        }

        return failures;
    }
}
