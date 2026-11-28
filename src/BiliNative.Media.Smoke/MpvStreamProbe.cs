using System.Diagnostics;
using System.Globalization;

namespace BiliNative.Media.Smoke;

/// <summary>One sample of a stream playing in a headless libmpv instance.</summary>
/// <param name="Elapsed">Seconds since loadfile.</param>
/// <param name="AudioPts">Audio clock; null while no audio is decoded.</param>
/// <param name="VideoFps">estimated-vf-fps: frames per second leaving the decoder; null while no picture flows.</param>
/// <param name="CacheAhead">demuxer-cache-duration: seconds buffered ahead of the playhead.</param>
internal sealed record MpvStreamSample(double Elapsed, double? TimePos, double? AudioPts, double? VideoFps, double? CacheAhead, bool PausedForCache);

/// <summary>What libmpv reported while playing a network stream.</summary>
internal sealed class MpvStreamReport
{
    public bool Loaded { get; set; }

    /// <summary>Seconds from loadfile to the first playback-restart (first frame shown).</summary>
    public double? FirstFrameSeconds { get; set; }

    public string? VideoParams { get; set; }

    public string? AudioParams { get; set; }

    public List<string> Tracks { get; } = [];

    public List<MpvStreamSample> Samples { get; } = [];

    public List<string> Errors { get; } = [];

    public List<string> Warnings { get; } = [];
}

internal static unsafe partial class MpvProbe
{
    /// <summary>
    /// Plays <paramref name="url"/> (with <paramref name="audioUrl"/> as an external audio track) for
    /// <paramref name="seconds"/> with no video or audio output and samples the clocks once a second.
    /// </summary>
    public static MpvStreamReport RunStream(
        string url,
        string? audioUrl,
        string userAgent,
        string referer,
        IReadOnlyList<KeyValuePair<string, string>> options,
        double seconds)
    {
        var report = new MpvStreamReport();
        var ctx = Create();
        if (ctx == 0)
        {
            throw new InvalidOperationException("mpv_create failed");
        }

        try
        {
            SetOptionString(ctx, "vo", "null");
            SetOptionString(ctx, "ao", "null");
            SetOptionString(ctx, "terminal", "no");
            SetOptionString(ctx, "config", "no");
            SetOptionString(ctx, "ytdl", "no");
            SetOptionString(ctx, "hwdec", "no");
            SetOptionString(ctx, "user-agent", userAgent);
            SetOptionString(ctx, "referrer", referer);
            foreach (var (name, value) in options)
            {
                Check(SetOptionString(ctx, name, value), $"option {name}");
            }
            Check(Initialize(ctx), "mpv_initialize");
            RequestLogMessages(ctx, "warn");

            var started = Stopwatch.StartNew();
            if (audioUrl is null)
            {
                RunCommand(ctx, "loadfile", url);
            }
            else
            {
                RunCommand(ctx, "loadfile", url, "replace", "-1", "audio-file=" + EscapeOption(audioUrl));
            }

            var probe = new MpvReport();
            if (!WaitFor(ctx, EventFileLoaded, TimeSpan.FromSeconds(20), probe))
            {
                report.Errors.AddRange(probe.Errors);
                return report;
            }
            report.Loaded = true;
            if (WaitFor(ctx, EventPlaybackRestart, TimeSpan.FromSeconds(20), probe))
            {
                report.FirstFrameSeconds = started.Elapsed.TotalSeconds;
            }

            var count = GetInt64(ctx, "track-list/count");
            for (var i = 0; i < count; i++)
            {
                report.Tracks.Add($"{GetString(ctx, $"track-list/{i}/type")}:{GetString(ctx, $"track-list/{i}/codec")}{(GetFlag(ctx, $"track-list/{i}/external") ? " (external)" : string.Empty)}");
            }

            var end = started.Elapsed.TotalSeconds + seconds;
            while (started.Elapsed.TotalSeconds < end)
            {
                Pump(ctx, TimeSpan.FromSeconds(1), probe);
                report.Samples.Add(new MpvStreamSample(
                    started.Elapsed.TotalSeconds,
                    Nullable(GetDouble(ctx, "time-pos")),
                    Nullable(GetDouble(ctx, "audio-pts")),
                    Nullable(GetDouble(ctx, "estimated-vf-fps")),
                    Nullable(GetDouble(ctx, "demuxer-cache-duration")),
                    GetFlag(ctx, "paused-for-cache")));
            }

            report.VideoParams = string.Create(CultureInfo.InvariantCulture,
                $"{GetString(ctx, "video-params/w")}x{GetString(ctx, "video-params/h")} {GetString(ctx, "video-codec")} {GetString(ctx, "video-params/pixelformat")}");
            report.AudioParams = string.Create(CultureInfo.InvariantCulture,
                $"{GetString(ctx, "audio-codec-name")} {GetString(ctx, "audio-params/samplerate")} Hz {GetString(ctx, "audio-params/channel-count")} ch");
            report.Errors.AddRange(probe.Errors);
            report.Warnings.AddRange(probe.Warnings);
            return report;
        }
        finally
        {
            TerminateDestroy(ctx);
        }
    }

    private static double? Nullable(double value) => double.IsNaN(value) ? null : value;

    /// <summary>mpv's <c>%length%value</c> quoting for per-file options.</summary>
    private static string EscapeOption(string value) =>
        string.Create(CultureInfo.InvariantCulture, $"%{System.Text.Encoding.UTF8.GetByteCount(value)}%{value}");
}
