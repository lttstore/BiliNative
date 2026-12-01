using System.Diagnostics;
using System.Globalization;
using System.Text;
using BiliNative.Media;
using BiliNative.Media.Internal;
using BiliNative.Media.Smoke;
using BiliNative.Network;
using BiliNative.Network.Models;
using BiliNative.Network.Session;
using Windows.Storage;

// Media smoke test: downloads public DASH streams, remuxes them to MP4/M4A, transcodes to MP3 and checks every output
// with an independent box parser, libmpv (headless) and the Windows property system.
// Usage: BiliNative.Media.Smoke [--dir <work folder>] [--keep] [--cleanup]
// Network: the playurl/detail/home-feed APIs plus ranged GETs of the chosen streams and covers.

Console.OutputEncoding = Encoding.UTF8;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

// Offline probe of video stream switching in libmpv; see QualitySwitchProbe.
if (args.Length > 0 && args[0] == "switch-probe")
{
    return QualitySwitchProbe.Run(args);
}

// The 精选 stream played entry after entry by one player; see SelectedStreamProbe.
if (args.Length > 0 && args[0] == "selected-probe")
{
    return SelectedStreamProbe.Run(args);
}

// Headless playback of PGC and live streams; see StreamProbes.
if (args.Length > 0 && args[0] == "pgc-probe")
{
    return await StreamProbes.RunPgcAsync(args);
}

if (args.Length > 0 && args[0] == "live-probe")
{
    return await StreamProbes.RunLiveAsync(args);
}

// Vulkan frame interpolation (fruc_vulkan), switched on and off in a playing player; see FrucProbe.
if (args.Length > 0 && args[0] == "fruc-probe")
{
    return await FrucProbe.RunAsync(args);
}

// AMD AMF frame interpolation (frc_amf) in the app's player; see FrcProbe.
if (args.Length > 0 && args[0] == "frc-probe")
{
    return await FrcProbe.RunAsync(args);
}

var workDir = Path.Combine(Path.GetTempPath(), "BiliNative.Media.Smoke");
var keep = args.Contains("--keep");
for (var i = 0; i < args.Length - 1; i++)
{
    if (args[i] == "--dir")
    {
        workDir = Path.GetFullPath(args[i + 1]);
    }
}

Directory.CreateDirectory(workDir);
if (args.Contains("--cleanup"))
{
    Console.WriteLine($"deleted {Cleanup(workDir)} media files in {workDir}");
    return 0;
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
using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(40));
var ct = cts.Token;
var downloader = new StreamDownloader(client);

Console.WriteLine($"== Inputs (work folder {workDir})");
const string KnownBvid = "BV1rp4y1e745";
const long KnownCid = 244954665;
var knownDetail = await client.Video.GetDetailAsync(KnownBvid, ct);
var knownPlay = await client.Player.GetPlayUrlAsync(new PlayUrlRequest { Bvid = KnownBvid, Cid = KnownCid, Quality = VideoQuality.P480, TryLook = true }, ct);
var knownAvc = knownPlay.Videos.Where(v => v.CodecId == VideoCodec.Avc && v.Id == VideoQuality.P480).FirstOrDefault()
    ?? knownPlay.Videos.Where(v => v.CodecId == VideoCodec.Avc).MinBy(v => v.Bandwidth)
    ?? throw new InvalidOperationException("no AVC stream");
var knownHevc = knownPlay.Videos.Where(v => v.CodecId == VideoCodec.Hevc).MinBy(v => v.Bandwidth);
var knownAudio = knownPlay.Audios.MaxBy(a => a.Bandwidth) ?? throw new InvalidOperationException("no audio stream");
Console.WriteLine($"  {KnownBvid} \"{knownDetail.Title}\" {knownDetail.DurationSeconds} s; video {knownAvc.Id} {knownAvc.Codecs} {knownAvc.Width}x{knownAvc.Height}; " +
    $"hevc {(knownHevc is null ? "-" : $"{knownHevc.Id} {knownHevc.Codecs}")}; audio {knownAudio.Id} {knownAudio.Codecs}");

var feedCard = await FindLongVideoAsync(client, ct);
var feedDetail = await client.Video.GetDetailAsync(feedCard.Bvid, ct);
var feedPlay = await client.Player.GetPlayUrlAsync(new PlayUrlRequest { Bvid = feedDetail.Bvid, Cid = feedDetail.Cid, Quality = VideoQuality.P720, TryLook = true }, ct);
var feedAvc = feedPlay.Videos.Where(v => v.CodecId == VideoCodec.Avc && v.Id == VideoQuality.P720).FirstOrDefault()
    ?? feedPlay.Videos.Where(v => v.CodecId == VideoCodec.Avc).MinBy(v => v.Bandwidth)
    ?? throw new InvalidOperationException("no AVC stream");
var feedAudio = feedPlay.Audios.MaxBy(a => a.Bandwidth) ?? throw new InvalidOperationException("no audio stream");
Console.WriteLine($"  {feedDetail.Bvid} ({feedDetail.DurationSeconds} s, UGC); video {feedAvc.Id} {feedAvc.Codecs} {feedAvc.Width}x{feedAvc.Height}; audio {feedAudio.Id} {feedAudio.Codecs}");

string In(string name) => Path.Combine(workDir, name);
// Feed picks change between runs, so their cached streams are keyed by BV id.
var feedVideoFile = In($"feed-{feedDetail.Bvid}-avc.m4s");
var feedAudioFile = In($"feed-{feedDetail.Bvid}-audio.m4s");
await downloader.DownloadAsync(knownAvc.AllUrls, In("known-avc.m4s"), ct);
await downloader.DownloadAsync(knownAudio.AllUrls, In("known-audio.m4s"), ct);
if (knownHevc is not null)
{
    await downloader.DownloadAsync(knownHevc.AllUrls, In("known-hevc.m4s"), ct);
}

await downloader.DownloadAsync(feedAvc.AllUrls, feedVideoFile, ct);
await downloader.DownloadAsync(feedAudio.AllUrls, feedAudioFile, ct);

var knownCover = await downloader.GetBytesAsync(Https(knownDetail.CoverUrl), ct);
var feedCover = await downloader.GetBytesAsync(Https(feedDetail.CoverUrl) + "@480w_270h.png", ct);
Console.WriteLine($"  covers: {CoverImage.Detect(knownCover)} {knownCover.Length} bytes, {CoverImage.Detect(feedCover)} {feedCover.Length} bytes");

var knownTags = new MediaTags { Title = knownDetail.Title, Artist = knownDetail.Owner.Name, Album = "哔哩哔哩", Comment = KnownBvid, Cover = knownCover };
var feedTags = new MediaTags { Title = feedDetail.Title, Artist = feedDetail.Owner.Name, Album = "哔哩哔哩", Comment = feedDetail.Bvid, Cover = feedCover };

var timings = new List<string>();

await RemuxCaseAsync("known AVC mp4", [In("known-avc.m4s"), In("known-audio.m4s")], In("known.mp4"), Mp4Brand.Video, knownTags);
await RemuxCaseAsync("known m4a", [In("known-audio.m4s")], In("known.m4a"), Mp4Brand.Audio, knownTags);
await Mp3CaseAsync("known mp3", In("known.m4a"), In("known.mp3"), knownTags);
if (knownHevc is not null)
{
    await RemuxCaseAsync("known HEVC mp4", [In("known-hevc.m4s"), In("known-audio.m4s")], In("known-hevc.mp4"), Mp4Brand.Video, knownTags);
}
else
{
    Console.WriteLine("\n== known HEVC mp4: the server offered no HEVC stream");
}

await RemuxCaseAsync("feed AVC mp4", [feedVideoFile, feedAudioFile], In("feed.mp4"), Mp4Brand.Video, feedTags);
await RemuxCaseAsync("feed m4a", [feedAudioFile], In("feed.m4a"), Mp4Brand.Audio, feedTags);
await Mp3CaseAsync("feed mp3", In("feed.m4a"), In("feed.mp3"), feedTags);

await SyntheticCaseAsync();
await UntaggedCaseAsync();
await ErrorCasesAsync();

Console.WriteLine("\n== Timings");
foreach (var line in timings)
{
    Console.WriteLine($"  {line}");
}

if (!keep)
{
    Console.WriteLine($"\n  deleted {Cleanup(workDir)} media files in the work folder");
}

Console.WriteLine();
Console.WriteLine(failures == 0 ? "ALL CHECKS PASSED" : $"{failures} CHECK(S) FAILED");
return failures == 0 ? 0 : 1;

async Task RemuxCaseAsync(string name, string[] inputs, string output, Mp4Brand brand, MediaTags tags)
{
    Console.WriteLine($"\n== {name}: {string.Join(" + ", inputs.Select(Path.GetFileName))} -> {Path.GetFileName(output)}");
    var reports = new List<double>();
    var watch = Stopwatch.StartNew();
    await Mp4Remuxer.RemuxAsync(inputs, output, brand, tags, new SyncProgress(reports.Add), ct);
    watch.Stop();
    var size = new FileInfo(output).Length;
    timings.Add($"remux {name}: {watch.Elapsed.TotalMilliseconds:F0} ms for {size / 1024.0 / 1024:F1} MiB ({size / 1024.0 / 1024 / watch.Elapsed.TotalSeconds:F0} MiB/s)");
    Console.WriteLine($"  remux {watch.Elapsed.TotalMilliseconds:F0} ms, {size} bytes, {reports.Count} progress reports, last {reports.LastOrDefault():F3}");
    Check(reports.Count > 0 && Math.Abs(reports[^1] - 1) < 1e-9 && reports.Zip(reports.Skip(1)).All(p => p.Second >= p.First), "progress rises monotonically to 1");
    Check(!File.Exists(output + ".tmp"), "no temporary file left");

    var sources = inputs.Select(p => FragmentedMp4Reader.Read(p, ct)).ToList();
    var file = ProgressiveMp4Inspector.Read(output);
    Console.WriteLine($"  boxes {string.Join(" ", file.TopLevel)}; ftyp {file.MajorBrand} [{string.Join(",", file.CompatibleBrands)}]; " +
        $"movie timescale {file.MovieTimescale}, duration {file.MovieDuration} ({(double)file.MovieDuration / file.MovieTimescale:F3} s), next_track_ID {file.NextTrackId}");
    Check(file.TopLevel.SequenceEqual(["ftyp", "moov", "mdat"]) && file.MoovStart < file.MdatStart, "layout is ftyp, moov, mdat (moov first)");
    Check(brand == Mp4Brand.Video ? file.MajorBrand == "isom" && file.CompatibleBrands.SequenceEqual(["isom", "iso2", "mp41"])
        : file.MajorBrand == "M4A " && file.CompatibleBrands.SequenceEqual(["M4A ", "mp42", "isom"]), "ftyp brands");
    Check(file.Tracks.Count == sources.Count && file.NextTrackId == sources.Count + 1, $"{file.Tracks.Count} tracks, ids 1..n");
    Check(file.MovieTimescale == sources[0].MovieTimescale, "movie timescale taken from the first input");

    ulong longest = 0;
    for (var t = 0; t < Math.Min(file.Tracks.Count, sources.Count); t++)
    {
        var src = sources[t];
        var dst = file.Tracks[t];
        var maxDuration = src.Samples.Max(s => s.Duration);
        var inSync = src.Samples.Count(s => s.IsSync);
        Console.WriteLine($"  track {dst.TrackId} {dst.Handler} {dst.SampleEntry}: {dst.Sizes.Length} samples (input {src.Samples.Count}), media {dst.MediaDuration}/{dst.Timescale} " +
            $"= {(double)dst.MediaDuration / dst.Timescale:F3} s (input {(double)src.MediaDuration / src.Timescale:F3} s, first tfdt {src.FirstDecodeTime}), " +
            $"{dst.TotalBytes} bytes, {dst.ChunkCount} chunks via {dst.ChunkOffsetBox}, ctts {(dst.HasCtts ? $"v{dst.CttsVersion}" : "none")}, " +
            $"stss {(dst.HasStss ? dst.SyncSampleCount.ToString(CultureInfo.InvariantCulture) : "none")} (input sync {inSync}), " +
            $"edits [{string.Join("; ", dst.Edits.Select(e => $"{e.SegmentDuration}@{e.MediaTime}"))}] (input [{string.Join("; ", (src.Edits ?? []).Select(e => $"{e.SegmentDuration}@{e.MediaTime}"))}])");
        Check(Math.Abs(dst.Sizes.Length - src.Samples.Count) <= 1, $"track {dst.TrackId}: sample count matches the input");
        Check((ulong)Math.Abs((long)dst.MediaDuration - (long)src.MediaDuration) <= maxDuration && dst.MdhdDuration == dst.MediaDuration,
            $"track {dst.TrackId}: duration matches the input and mdhd");
        Check(dst.TotalBytes == src.TotalSampleBytes, $"track {dst.TrackId}: sample bytes match the input");
        Check(dst.SampleEntry == FourCC.ToString(System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(src.Stsd.AsSpan(8 + 4 + 4 + 4))),
            $"track {dst.TrackId}: stsd entry copied ({dst.SampleEntry})");
        Check(dst.HasStss == (inSync != src.Samples.Count) && dst.SyncSampleCount == inSync, $"track {dst.TrackId}: sync samples match");
        Check(dst.TkhdFlags == 7, $"track {dst.TrackId}: tkhd flags 7");
        var inside = true;
        for (var i = 0; i < dst.Sizes.Length; i++)
        {
            inside &= dst.Offsets[i] >= file.MdatPayloadStart && dst.Offsets[i] + dst.Sizes[i] <= file.MdatEnd;
        }

        Check(inside, $"track {dst.TrackId}: every sample lies inside mdat");
        Check(CompareSampleBytes(src, output, dst), $"track {dst.TrackId}: sampled sample bytes equal the input");

        var inStart = PresentationStart(src.Edits ?? [], src.MovieTimescale, src.Timescale, src.FirstDecodeTime, src.Samples.Take(256).Select(s => (s.Duration, s.CompositionOffset)));
        var outStart = PresentationStart(dst.Edits, file.MovieTimescale, dst.Timescale, 0, dst.Durations.Take(256).Zip(dst.CompositionOffsets));
        Console.WriteLine($"  track {dst.TrackId}: first presentation time input {inStart:F6} s, output {outStart:F6} s");
        Check(Math.Abs(inStart - outStart) < 0.5 / dst.Timescale + 1e-6, $"track {dst.TrackId}: first presentation time preserved");
        longest = Math.Max(longest, dst.TkhdDuration);
    }

    Check(file.MovieDuration == longest, "mvhd duration = longest track");
    if (file.Tracks.Count > 1)
    {
        Console.WriteLine($"  interleave: max lead of a chunk over earlier-written chunks {MaxInterleaveSkew(file):F3} s");
        Check(MaxInterleaveSkew(file) < 1.0, "chunks interleaved by time (skew < 1 s)");
    }

    Check(file.TextTags.GetValueOrDefault("©nam") == tags.Title && file.TextTags.GetValueOrDefault("©ART") == tags.Artist &&
          file.TextTags.GetValueOrDefault("©alb") == tags.Album && file.TextTags.GetValueOrDefault("©cmt") == tags.Comment, "ilst text tags");
    var expectedCover = CoverImage.Detect(tags.Cover) switch { CoverFormat.Jpeg => 13u, CoverFormat.Png => 14u, _ => 0u };
    Check(file.Cover is { } cover && cover.Type == expectedCover && cover.Length == tags.Cover!.Length, $"covr type {file.Cover?.Type} ({file.Cover?.Length} bytes)");

    // The cover is exposed by mpv as an extra album-art video track.
    MpvChecks(output, brand == Mp4Brand.Video ? ["video", "audio", "video (albumart)"] : ["audio", "video (albumart)"], tags);
    await WindowsChecksAsync(output, brand == Mp4Brand.Video, tags, sources.Max(s => (double)s.MediaDuration / s.Timescale));
}

async Task Mp3CaseAsync(string name, string input, string output, MediaTags tags)
{
    Console.WriteLine($"\n== {name}: {Path.GetFileName(input)} -> {Path.GetFileName(output)} (320 kbps)");
    var reports = new List<double>();
    var watch = Stopwatch.StartNew();
    await AudioTranscoder.ToMp3Async(input, output, tags, 320_000, new SyncProgress(reports.Add), ct);
    watch.Stop();
    var size = new FileInfo(output).Length;
    var inputSeconds = ProgressiveMp4Inspector.Read(input).Tracks[0] is var a ? (double)a.MediaDuration / a.Timescale : 0;
    timings.Add($"mp3 {name}: {watch.Elapsed.TotalMilliseconds:F0} ms for {inputSeconds:F0} s of audio ({inputSeconds / watch.Elapsed.TotalSeconds:F0}x realtime), {size / 1024.0 / 1024:F1} MiB");
    Console.WriteLine($"  transcode {watch.Elapsed.TotalMilliseconds:F0} ms, {size} bytes ({size * 8 / inputSeconds / 1000:F0} kbps average), {reports.Count} progress reports, last {reports.LastOrDefault():F3}");
    Check(reports.Count > 1 && Math.Abs(reports[^1] - 1) < 1e-9, "progress reported up to 1");
    var leftovers = Directory.GetFiles(Path.GetDirectoryName(output)!, Path.GetFileName(output) + ".*")
        .Where(f => !string.Equals(f, output, StringComparison.OrdinalIgnoreCase)).ToArray();
    Check(leftovers.Length == 0, $"no temporary files left ({leftovers.Length})");

    var bytes = File.ReadAllBytes(output);
    var tagSize = bytes[6] << 21 | bytes[7] << 14 | bytes[8] << 7 | bytes[9];
    var frames = new List<string>();
    for (var p = 10; p + 10 <= 10 + tagSize;)
    {
        var id = Encoding.ASCII.GetString(bytes, p, 4);
        var length = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(p + 4));
        frames.Add($"{id}({length})");
        p += 10 + length;
    }

    var audioStart = 10 + tagSize;
    Console.WriteLine($"  ID3v2.{bytes[3]} tag {tagSize} bytes: {string.Join(" ", frames)}; audio starts with {bytes[audioStart]:X2} {bytes[audioStart + 1]:X2}");
    Check(bytes[0] == 'I' && bytes[1] == 'D' && bytes[2] == '3' && bytes[3] == 3, "ID3v2.3 header");
    Check(frames.Select(f => f[..4]).Order().SequenceEqual(new[] { "APIC", "COMM", "TALB", "TIT2", "TPE1" }.Order()), "frames TIT2 TPE1 TALB COMM APIC");
    Check(bytes[audioStart] == 0xFF && (bytes[audioStart + 1] & 0xE0) == 0xE0, "MPEG frame sync right after the tag (no second ID3 tag)");

    MpvChecks(output, ["audio", "video (albumart)"], tags);
    await WindowsChecksAsync(output, false, tags, inputSeconds);
}

void MpvChecks(string path, string[] expectedTracks, MediaTags tags)
{
    var mpv = MpvProbe.Run(path, [50, 90]);
    Console.WriteLine($"  mpv: duration {mpv.Duration:F3} s; tracks {string.Join(", ", mpv.Tracks)}; title \"{mpv.Title}\"; artist \"{mpv.Artist}\"");
    foreach (var (target, after, played) in mpv.Seeks)
    {
        Console.WriteLine($"  mpv: seek to {target:F2} s -> time-pos {after:F3} s, after 1.5 s playing {played:F3} s");
    }

    foreach (var line in mpv.Warnings.Take(10))
    {
        Console.WriteLine($"  mpv warn: {line}");
    }

    foreach (var line in mpv.Errors)
    {
        Console.WriteLine($"  mpv error: {line}");
    }

    Check(mpv.Loaded && mpv.Duration > 0, "mpv loads the file and reports a duration");
    var kinds = mpv.Tracks.Select(t => t.Split(':')[0] + (t.Contains("(albumart)", StringComparison.Ordinal) ? " (albumart)" : string.Empty)).Order().ToArray();
    Check(kinds.SequenceEqual(expectedTracks.Order()), $"mpv track list is {string.Join(" + ", expectedTracks)}");
    Check(mpv.Title == tags.Title && mpv.Artist == tags.Artist, "mpv metadata has title and artist");
    Check(mpv.Seeks.Count == 2 && mpv.Seeks.All(s => Math.Abs(s.After - s.Target) < 1.0 && s.Played > s.After + 0.5), "seeks to 50 % and 90 % land and playback advances");
    Check(mpv.Errors.Count == 0, "no errors in the mpv log");
}

async Task WindowsChecksAsync(string path, bool video, MediaTags tags, double expectedSeconds)
{
    var file = await StorageFile.GetFileFromPathAsync(path);
    if (video)
    {
        var properties = await file.Properties.GetVideoPropertiesAsync();
        Console.WriteLine($"  Windows: video duration {properties.Duration.TotalSeconds:F3} s, {properties.Width}x{properties.Height}, title \"{properties.Title}\"");
        Check(Math.Abs(properties.Duration.TotalSeconds - expectedSeconds) < 1.5, "Windows reports the video duration");
    }
    else
    {
        var properties = await file.Properties.GetMusicPropertiesAsync();
        Console.WriteLine($"  Windows: music duration {properties.Duration.TotalSeconds:F3} s, title \"{properties.Title}\", artist \"{properties.Artist}\", album \"{properties.Album}\", bitrate {properties.Bitrate}");
        Check(Math.Abs(properties.Duration.TotalSeconds - expectedSeconds) < 1.5, "Windows reports the audio duration");
        Check(properties.Title == tags.Title && properties.Artist == tags.Artist, "Windows reads title and artist");
    }
}

async Task SyntheticCaseAsync()
{
    Console.WriteLine("\n== synthetic fragment layouts (re-fragmented known inputs)");
    var originalVideo = FragmentedMp4Reader.Read(In("known-avc.m4s"), ct);
    var originalAudio = FragmentedMp4Reader.Read(In("known-audio.m4s"), ct);
    var synthVideo = In("synthetic-video.m4s");
    var synthAudio = In("synthetic-audio.m4s");
    var shift = SyntheticFragments.WriteVideoVariant(In("known-avc.m4s"), synthVideo);
    SyntheticFragments.WriteAudioVariant(In("known-audio.m4s"), synthAudio, originalAudio.Timescale);
    var video = FragmentedMp4Reader.Read(synthVideo, ct);
    var audio = FragmentedMp4Reader.Read(synthAudio, ct);
    Console.WriteLine($"  video: composition shift {shift}, {video.Samples.Count} samples, {video.Samples.Count(x => x.CompositionOffset < 0)} negative offsets; audio: first tfdt {audio.FirstDecodeTime}, edit list {(audio.Edits is null ? "none" : "present")}");
    Check(video.Samples.Count == originalVideo.Samples.Count &&
          video.Samples.Zip(originalVideo.Samples).All(z => z.First.Size == z.Second.Size && z.First.Duration == z.Second.Duration &&
              z.First.IsSync == z.Second.IsSync && z.First.CompositionOffset == z.Second.CompositionOffset - shift),
        "video: two trafs per moof, explicit base offset, first-sample/default flags and signed offsets parse to the original samples");
    Check(audio.Samples.Count == originalAudio.Samples.Count && audio.Edits is null && audio.FirstDecodeTime == originalAudio.Timescale &&
          audio.Samples.Zip(originalAudio.Samples).All(z => z.First.Size == z.Second.Size && z.First.Duration == z.Second.Duration),
        "audio: default-base-is-moof, two truns, tfhd default duration, tfdt v1 and 64-bit mdat parse to the original samples");

    var output = In("synthetic.mp4");
    await RemuxCaseAsync("synthetic mp4", [synthVideo, synthAudio], output, Mp4Brand.Video, knownTags);
    var file = ProgressiveMp4Inspector.Read(output);
    Check(file.Tracks[0].HasCtts && file.Tracks[0].CttsVersion == 1, "negative composition offsets give ctts version 1");
    var edits = file.Tracks[1].Edits;
    Check(edits.Count == 2 && edits[0].MediaTime == -1 && edits[0].SegmentDuration == file.MovieTimescale && edits[1].MediaTime == 0,
        $"late-starting audio without an edit list gets a 1 s empty edit [{string.Join("; ", edits.Select(x => $"{x.SegmentDuration}@{x.MediaTime}"))}]");
    File.Delete(synthVideo);
    File.Delete(synthAudio);
}

async Task UntaggedCaseAsync()
{
    Console.WriteLine("\n== known m4a without tags");
    var output = In("known-untagged.m4a");
    await Mp4Remuxer.RemuxAsync([In("known-audio.m4s")], output, Mp4Brand.Audio, null, null, ct);
    var file = ProgressiveMp4Inspector.Read(output);
    Check(file.TextTags.Count == 0 && file.Cover is null, "no udta/meta written");
    var mpv = MpvProbe.Run(output, [50]);
    Console.WriteLine($"  mpv: duration {mpv.Duration:F3} s; tracks {string.Join(", ", mpv.Tracks)}; {mpv.Warnings.Count} warnings, {mpv.Errors.Count} errors");
    foreach (var line in mpv.Warnings.Concat(mpv.Errors))
    {
        Console.WriteLine($"  mpv log: {line}");
    }

    Check(mpv.Loaded && mpv.Tracks.Count == 1 && mpv.Warnings.Count == 0 && mpv.Errors.Count == 0, "mpv plays it with a clean log");

    Console.WriteLine("\n== known m4a with text tags only");
    var textOnly = In("known-text-tags.m4a");
    await Mp4Remuxer.RemuxAsync([In("known-audio.m4s")], textOnly, Mp4Brand.Audio, knownTags with { Cover = null }, null, ct);
    var textMpv = MpvProbe.Run(textOnly, [50]);
    Console.WriteLine($"  mpv: tracks {string.Join(", ", textMpv.Tracks)}; title \"{textMpv.Title}\"; {textMpv.Warnings.Count} warnings, {textMpv.Errors.Count} errors");
    Check(textMpv.Loaded && textMpv.Title == knownTags.Title && textMpv.Warnings.Count == 0 && textMpv.Errors.Count == 0,
        "mpv reads the tags with a clean log (the 'timescale not set' warning comes only with a cover)");
}

async Task ErrorCasesAsync()
{
    Console.WriteLine("\n== Error handling");
    var twoTracks = await Expect<MediaFormatException>(() => Mp4Remuxer.RemuxAsync([In("known.mp4")], In("err.mp4"), Mp4Brand.Video, null, null, ct));
    Check(twoTracks?.Message.Contains("2 tracks", StringComparison.Ordinal) == true, $"two-track input rejected: {twoTracks?.Message}");
    var progressive = await Expect<MediaFormatException>(() => Mp4Remuxer.RemuxAsync([In("known.m4a")], In("err.m4a"), Mp4Brand.Audio, null, null, ct));
    Check(progressive is not null, $"progressive input rejected: {progressive?.Message}");

    var truncated = In("truncated.m4s");
    var source = File.ReadAllBytes(In("known-audio.m4s"));
    File.WriteAllBytes(truncated, source.AsSpan(0, source.Length * 2 / 3).ToArray());
    var cut = await Expect<MediaFormatException>(() => Mp4Remuxer.RemuxAsync([truncated], In("err.m4a"), Mp4Brand.Audio, null, null, ct));
    Check(cut is not null, $"truncated input rejected: {cut?.Message}");
    File.Delete(truncated);

    using var cancel = new CancellationTokenSource();
    var started = false;
    var task = Mp4Remuxer.RemuxAsync([feedVideoFile, feedAudioFile], In("cancel.mp4"), Mp4Brand.Video, null,
        new SyncProgress(p =>
        {
            if (!started && p > 0)
            {
                started = true;
                cancel.Cancel();
            }
        }), cancel.Token);
    var canceled = await Expect<OperationCanceledException>(() => task);
    Check(canceled is not null && !File.Exists(In("cancel.mp4")) && !File.Exists(In("cancel.mp4.tmp")), "cancellation mid-copy leaves no output or temporary file");

    using var cancelMp3 = new CancellationTokenSource();
    var encodeStarted = 0.0;
    var mp3Task = AudioTranscoder.ToMp3Async(In("feed.m4a"), In("cancel.mp3"), feedTags, 320_000,
        new SyncProgress(p =>
        {
            if (encodeStarted == 0 && p > 0.2)
            {
                encodeStarted = p;
                cancelMp3.Cancel();
            }
        }), cancelMp3.Token);
    var canceledMp3 = await Expect<OperationCanceledException>(() => mp3Task);
    Console.WriteLine($"  MP3 encode cancelled at {encodeStarted:P0}");
    var mp3Leftovers = Directory.GetFiles(workDir, "cancel.mp3*");
    Check(canceledMp3 is not null && mp3Leftovers.Length == 0, $"MP3 cancellation leaves no files ({mp3Leftovers.Length})");
}

static async Task<T?> Expect<T>(Func<Task> action)
    where T : Exception
{
    try
    {
        await action();
        return null;
    }
    catch (T ex)
    {
        return ex;
    }
}

static bool CompareSampleBytes(SourceTrack source, string outputPath, InspectedTrack output)
{
    using var input = File.OpenRead(source.Path);
    using var result = File.OpenRead(outputPath);
    var count = source.Samples.Count;
    var step = Math.Max(1, count / 400);
    var indices = Enumerable.Range(0, (count + step - 1) / step).Select(k => k * step).Append(count - 1).Distinct();
    foreach (var i in indices)
    {
        var size = source.Samples[i].Size;
        if (size != output.Sizes[i])
        {
            return false;
        }

        var a = new byte[size];
        var b = new byte[size];
        input.Position = source.Samples[i].Offset;
        input.ReadExactly(a);
        result.Position = output.Offsets[i];
        result.ReadExactly(b);
        if (!a.AsSpan().SequenceEqual(b))
        {
            return false;
        }
    }

    return true;
}

static double PresentationStart(IReadOnlyList<EditEntry> edits, uint movieTimescale, uint timescale, ulong firstDecodeTime, IEnumerable<(uint Duration, int Offset)> samples)
{
    var dts = (long)firstDecodeTime;
    var minPts = long.MaxValue;
    foreach (var (duration, offset) in samples)
    {
        minPts = Math.Min(minPts, dts + offset);
        dts += duration;
    }

    double empty = 0;
    foreach (var edit in edits)
    {
        if (edit.MediaTime < 0)
        {
            empty += (double)edit.SegmentDuration / movieTimescale;
            continue;
        }

        return empty + Math.Max(0, minPts - edit.MediaTime) / (double)timescale;
    }

    return empty + minPts / (double)timescale;
}

static double MaxInterleaveSkew(ProgressiveMp4Inspector file)
{
    // Chunk start times on the movie timeline (decode time after any leading empty edit), in file order; the skew is
    // how far a chunk starts before the latest start already written.
    var chunks = new List<(long Offset, double Start)>();
    foreach (var track in file.Tracks)
    {
        double time = track.Edits.TakeWhile(e => e.MediaTime < 0).Sum(e => (double)e.SegmentDuration) / file.MovieTimescale;
        long previousEnd = -1;
        for (var i = 0; i < track.Sizes.Length; i++)
        {
            if (track.Offsets[i] != previousEnd)
            {
                chunks.Add((track.Offsets[i], time));
            }

            previousEnd = track.Offsets[i] + track.Sizes[i];
            time += (double)track.Durations[i] / track.Timescale;
        }
    }

    double latest = 0;
    double skew = 0;
    foreach (var (_, start) in chunks.OrderBy(c => c.Offset))
    {
        skew = Math.Max(skew, latest - start);
        latest = Math.Max(latest, start);
    }

    return skew;
}

static async Task<VideoCard> FindLongVideoAsync(BiliClient client, CancellationToken ct)
{
    var cursor = new HomeFeedCursor { PageSize = 30 };
    for (var page = 0; page < 5; page++)
    {
        var feed = await client.Home.GetRecommendAsync(cursor, ct);
        var card = feed.Items.Where(c => c.DurationSeconds is >= 600 and <= 1500).OrderBy(c => c.DurationSeconds).FirstOrDefault();
        if (card is not null)
        {
            return card;
        }
    }

    throw new InvalidOperationException("no 10-25 minute video in the home feed");
}

static string Https(string url) => url.StartsWith("//", StringComparison.Ordinal) ? "https:" + url : url.Replace("http://", "https://", StringComparison.Ordinal);

static int Cleanup(string dir)
{
    var count = 0;
    foreach (var pattern in new[] { "*.m4s", "*.mp4", "*.m4a", "*.mp3", "*.tmp", "*.part" })
    {
        foreach (var file in Directory.GetFiles(dir, pattern))
        {
            File.Delete(file);
            count++;
        }
    }

    return count;
}

/// <summary>Invokes the callback on the reporting thread, so values arrive in order.</summary>
internal sealed class SyncProgress(Action<double> callback) : IProgress<double>
{
    public void Report(double value) => callback(value);
}
