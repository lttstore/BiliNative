using System.Globalization;
using System.Runtime.InteropServices;
using BiliNative.Player.Interop;

namespace BiliNative.Player;

/// <summary>One of several encodings of the same video (a quality tier in one codec).</summary>
/// <param name="Key">Name the variant is selected by; letters, digits and dashes only.</param>
/// <param name="Url">Video stream URL.</param>
/// <param name="Codec">mpv codec name (<c>h264</c>, <c>hevc</c>, <c>av1</c>), shown until the stream is opened.</param>
public sealed record VideoVariant(string Key, string Url, string Codec, int Width, int Height);

/// <summary>Media to open: a DASH video track plus an optional separate audio track.</summary>
/// <param name="VideoUrl">Video (or muxed) stream URL.</param>
/// <param name="AudioUrl">Separate audio stream URL, or null.</param>
/// <param name="StartSeconds">Initial position.</param>
/// <param name="Title">Media title reported by mpv.</param>
/// <param name="StartPaused">Open without starting playback.</param>
public sealed record MediaSource(string VideoUrl, string? AudioUrl, double StartSeconds = 0, string? Title = null, bool StartPaused = false)
{
    /// <summary>
    /// Every encoding of the video, <see cref="VideoUrl"/> among them. When set, all of them are loaded as video
    /// tracks of one file, of which only the selected one is opened and read, so that
    /// <see cref="MpvPlayer.SelectVariant"/> can change the picture while the audio plays on.
    /// </summary>
    public IReadOnlyList<VideoVariant>? Variants { get; init; }

    /// <summary>
    /// Length of the video in seconds; required with <see cref="Variants"/>. A variant that is not open yet has
    /// no length of its own, and without one mpv reports the end of what it has buffered as the duration.
    /// </summary>
    public double DurationSeconds { get; init; }

    /// <summary>Subtitle files to load and show from the start.</summary>
    public IReadOnlyList<string>? SubtitleFiles { get; init; }
}

/// <summary>Why the current file ended.</summary>
public enum EndReason
{
    Eof = 0,
    Stop = 2,
    Quit = 3,
    Error = 4,
    Redirect = 5,
}

/// <summary>Seek precision.</summary>
public enum SeekMode
{
    /// <summary>Decode to the exact target (used when a drag is released).</summary>
    Exact,

    /// <summary>Jump to the nearest keyframe (cheap; used while dragging).</summary>
    Keyframe,
}

/// <summary>
/// Thin wrapper around one libmpv instance rendering into a native window (<c>wid</c>).
/// Events are raised on the mpv event thread; callers marshal to their UI thread.
/// </summary>
public sealed class MpvPlayer : IDisposable
{
    private const ulong ObserveTimePos = 1;
    private const ulong ObserveDuration = 2;
    private const ulong ObservePause = 3;
    private const ulong ObservePausedForCache = 4;
    private const ulong ObserveCacheTime = 5;
    private const ulong ObserveVolume = 6;
    private const ulong ObserveMute = 7;
    private const ulong ObserveSpeed = 8;
    private const ulong ObserveEofReached = 9;
    private const ulong ObserveCacheBuffering = 10;
    private const ulong ObserveSeeking = 11;
    private const ulong ObserveVideoFlow = 12;
    private const ulong ObserveCoreIdle = 13;
    private const ulong ObserveWindowSize = 14;

    private readonly nint _ctx;
    private readonly Thread _eventThread;
    private int _disposed;

    // mpv event thread.
    private bool _videoFlowing;

    private MpvPlayer(nint ctx)
    {
        _ctx = ctx;
        _eventThread = new Thread(EventLoop) { IsBackground = true, Name = "mpv-events" };
    }

    public event Action<double>? PositionChanged;

    public event Action<double>? DurationChanged;

    public event Action<bool>? PauseChanged;

    /// <summary>True while playback is stalled waiting for network data.</summary>
    public event Action<bool>? BufferingChanged;

    /// <summary>Buffering progress in percent while stalled.</summary>
    public event Action<int>? BufferingProgressChanged;

    /// <summary>Seconds of media buffered ahead of the playhead.</summary>
    public event Action<double>? CacheAheadChanged;

    public event Action<double>? VolumeChanged;

    public event Action<bool>? MuteChanged;

    public event Action<double>? SpeedChanged;

    public event Action<bool>? EofReachedChanged;

    public event Action<bool>? SeekingChanged;

    /// <summary>
    /// True while the playback core is not playing: paused, waiting for data, restarting after a seek or a load,
    /// or with nothing to play.
    /// </summary>
    public event Action<bool>? CoreIdleChanged;

    /// <summary>
    /// False from the moment the video decoder is restarted (a change of video track) until frames of the new
    /// track are being shown again; true then.
    /// </summary>
    public event Action<bool>? VideoFlowChanged;

    /// <summary>Raised when mpv starts opening a file; every event of that file follows it.</summary>
    public event Action? FileStarted;

    public event Action? FileLoaded;

    /// <summary>Raised after a seek or start once frames flow again.</summary>
    public event Action? PlaybackRestarted;

    public event Action<EndReason, string?>? FileEnded;

    /// <summary>Raised when the audio filter chain or the audio output was set up again.</summary>
    public event Action? AudioReconfigured;

    /// <summary>Raised when the size or shape of the picture that is shown may have changed.</summary>
    public event Action? VideoReconfigured;

    /// <summary>Raised when the window rendered into has taken a new size.</summary>
    public event Action? WindowResized;

    public event Action<string, string>? LogMessage;

    /// <summary>
    /// Creates and initializes a player that renders into <paramref name="windowHandle"/>.
    /// </summary>
    /// <param name="windowHandle">Native window used as mpv's <c>wid</c>.</param>
    /// <param name="options">Extra options applied after the defaults (name, value).</param>
    public static MpvPlayer Create(nint windowHandle, IEnumerable<KeyValuePair<string, string>>? options = null)
    {
        var ctx = MpvNative.Create();
        if (ctx == 0)
        {
            throw new InvalidOperationException("mpv_create failed.");
        }

        var player = new MpvPlayer(ctx);
        try
        {
            foreach (var (name, value) in DefaultOptions(windowHandle))
            {
                player.SetOptionChecked(name, value);
            }
            if (options is not null)
            {
                foreach (var (name, value) in options)
                {
                    player.SetOptionChecked(name, value);
                }
            }

            Check(MpvNative.Initialize(ctx), "mpv_initialize");
            MpvNative.RequestLogMessages(ctx, "warn");
            player.Observe();
            player._eventThread.Start();
            return player;
        }
        catch
        {
            MpvNative.TerminateDestroy(ctx);
            throw;
        }
    }

    private static IEnumerable<KeyValuePair<string, string>> DefaultOptions(nint wid)
    {
        static KeyValuePair<string, string> O(string k, string v) => new(k, v);

        // Embedding: render into our child window, never take input or draw OSD/OSC.
        yield return O("wid", wid.ToString(CultureInfo.InvariantCulture));
        yield return O("config", "no");
        yield return O("terminal", "no");
        yield return O("load-scripts", "no");
        yield return O("ytdl", "no");
        yield return O("osc", "no");
        yield return O("osd-level", "0");
        yield return O("input-default-bindings", "no");
        yield return O("input-vo-keyboard", "no");
        yield return O("input-cursor", "no");
        yield return O("input-media-keys", "no");
        yield return O("cursor-autohide", "no");
        yield return O("idle", "yes");
        yield return O("force-window", "yes");
        yield return O("keep-open", "yes");
        yield return O("background", "color");
        yield return O("background-color", "#000000");
        yield return O("audio-file-auto", "no");
        yield return O("sub-auto", "no");

        // Rendering: D3D11 with zero-copy hardware decoding, software fallback. The context follows the API, so that
        // changing gpu-api alone moves a playing player to another one (Vulkan for frame interpolation): each
        // option set while playing replaces the renderer at once, and a context that does not match fails it.
        yield return O("vo", "gpu-next");
        yield return O("gpu-api", "d3d11");
        yield return O("gpu-context", "auto");
        yield return O("hwdec", "d3d11va,auto-safe");

        // Never drop frames in the VO. Some drivers (AMD integrated GPUs on high-refresh panels) report present
        // timings that make mpv misjudge on-time frames as late; the default framedrop=vo then discards bursts of
        // 5-10 frames every few seconds, a visible periodic stutter. Hardware decoding keeps up, so no frame
        // actually arrives late and A/V sync stays exact.
        yield return O("framedrop", "no");
        yield return O("hwdec-codecs", "all");

        // Video is only decoded on a thread of its own while a newly selected variant catches up (SelectVariant).
        // Frames waiting in that thread's queue are hardware surfaces out of the decoder's fixed pool; at the
        // default queue length the pool runs out and hardware decoding is abandoned.
        yield return O("vd-queue-max-samples", "3");

        // Network and buffering: generous forward cache, a back buffer so seeking backwards
        // does not refetch, and automatic reconnects on dropped connections.
        yield return O("cache", "yes");
        yield return O("demuxer-max-bytes", "256MiB");
        yield return O("demuxer-max-back-bytes", "128MiB");
        yield return O("demuxer-readahead-secs", "60");
        yield return O("cache-pause-wait", "1");
        yield return O("network-timeout", "15");
        yield return O("stream-lavf-o", "reconnect=1,reconnect_streamed=1,reconnect_on_network_error=1,reconnect_delay_max=4");
        yield return O("volume-max", "100");
    }

    /// <summary>Sets an option or property by name (string form).</summary>
    public void SetProperty(string name, string value)
    {
        ThrowIfDisposed();
        Check(MpvNative.SetPropertyString(_ctx, name, value), $"set {name}");
    }

    public string? GetPropertyString(string name)
    {
        ThrowIfDisposed();
        unsafe
        {
            nint result = 0;
            if (MpvNative.GetProperty(_ctx, name, MpvFormat.String, &result) < 0 || result == 0)
            {
                return null;
            }
            try
            {
                return Marshal.PtrToStringUTF8(result);
            }
            finally
            {
                MpvNative.Free(result);
            }
        }
    }

    public double? GetPropertyDouble(string name)
    {
        ThrowIfDisposed();
        unsafe
        {
            double value;
            return MpvNative.GetProperty(_ctx, name, MpvFormat.Double, &value) >= 0 ? value : null;
        }
    }

    /// <summary>Sets the HTTP identity used for all stream requests.</summary>
    public void SetHttpHeaders(string userAgent, string referer)
    {
        SetProperty("user-agent", userAgent);
        SetProperty("referrer", referer);
    }

    /// <summary>Opens <paramref name="source"/>, replacing whatever is playing.</summary>
    public void Load(MediaSource source)
    {
        ThrowIfDisposed();
        var fileOptions = new List<string>(6);
        var file = source.VideoUrl;
        if (source.Variants is { Count: > 0 } variants && source.DurationSeconds > 0)
        {
            var length = source.DurationSeconds.ToString("0.###", CultureInfo.InvariantCulture);
            // An EDL in which every variant is a stream of its own (the layout mpv uses for DASH): delay_open keeps
            // a variant closed until its track is selected. Tracks are numbered in the order given.
            file = "edl://" + string.Join(';', variants.Select(v =>
                $"!new_stream;!no_clip;!no_chapters;!delay_open,media_type=video,codec={v.Codec}" +
                (v.Width > 0 && v.Height > 0 ? string.Create(CultureInfo.InvariantCulture, $",w={v.Width},h={v.Height}") : string.Empty) +
                $";!track_meta,title={v.Key};{Escape(v.Url)},length={length}"));
            var selected = Math.Max(0, variants.ToList().FindIndex(v => v.Url == source.VideoUrl));
            fileOptions.Add("vid=" + (selected + 1).ToString(CultureInfo.InvariantCulture));
        }
        if (source.SubtitleFiles is { Count: > 0 } subtitles)
        {
            fileOptions.Add("sub-files=" + Escape(string.Join(';', subtitles)));
        }
        if (!string.IsNullOrEmpty(source.AudioUrl))
        {
            fileOptions.Add("audio-file=" + Escape(source.AudioUrl));
        }
        if (source.StartSeconds > 0)
        {
            fileOptions.Add("start=" + source.StartSeconds.ToString("0.###", CultureInfo.InvariantCulture));
        }
        if (!string.IsNullOrEmpty(source.Title))
        {
            fileOptions.Add("force-media-title=" + Escape(source.Title));
        }
        fileOptions.Add("pause=" + (source.StartPaused ? "yes" : "no"));

        Check(
            MpvNative.Command(_ctx, ["loadfile", file, "replace", "-1", string.Join(',', fileOptions)], async: true),
            "loadfile");
    }

    /// <summary>
    /// Makes the variant named <paramref name="key"/> (see <see cref="MediaSource.Variants"/>) the video track.
    /// The audio is not touched; the picture stands still until the new track has been opened and decoded up to
    /// the playback position: <see cref="VideoFlowChanged"/> reports its first frame, and
    /// <see cref="IsPictureInStep"/> that it has caught up. Until <see cref="EndVariantCatchUp"/> the video is
    /// decoded on a thread of its own: decoding seconds of video at once on the playback loop keeps it from
    /// feeding the audio device in time (heard as a drop-out, mostly above normal speed).
    /// Waits for mpv's playback loop: call it off the UI thread.
    /// </summary>
    /// <returns>False when the file being played has no such variant.</returns>
    public bool SelectVariant(string key)
    {
        ThrowIfDisposed();
        SetProperty("vd-queue-enable", "yes");
        var count = (int)(GetPropertyDouble("track-list/count") ?? 0);
        for (var i = 0; i < count; i++)
        {
            if (GetPropertyString($"track-list/{i}/type") == "video" && GetPropertyString($"track-list/{i}/title") == key &&
                GetPropertyString($"track-list/{i}/id") is { } id)
            {
                SetProperty("vid", id);
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Whether the frame on screen is the one the audio calls for, within <paramref name="toleranceSeconds"/>.
    /// A file without audio is always in step. Waits for mpv's playback loop.
    /// </summary>
    public bool IsPictureInStep(double toleranceSeconds) =>
        GetPropertyDouble("audio-pts") is not { } audio ||
        (GetPropertyDouble("time-pos") is { } picture && Math.Abs(audio - picture) <= toleranceSeconds);

    /// <summary>Returns video decoding to the playback loop once a variant selected by <see cref="SelectVariant"/> plays in step.</summary>
    public void EndVariantCatchUp() => CommandAsync("set", "vd-queue-enable", "no");

    public void Stop() => CommandAsync("stop");

    public void Play() => SetProperty("pause", "no");

    public void Pause() => SetProperty("pause", "yes");

    public void TogglePause() => CommandAsync("cycle", "pause");

    public void Seek(double seconds, SeekMode mode = SeekMode.Exact)
        => CommandAsync(
            "seek",
            Math.Max(0, seconds).ToString("0.###", CultureInfo.InvariantCulture),
            mode == SeekMode.Exact ? "absolute+exact" : "absolute+keyframes");

    public void SetSpeed(double speed) => SetProperty("speed", speed.ToString("0.##", CultureInfo.InvariantCulture));

    public void SetVolume(double volume) => SetProperty("volume", Math.Clamp(volume, 0, 100).ToString("0", CultureInfo.InvariantCulture));

    public void SetMute(bool muted) => SetProperty("mute", muted ? "yes" : "no");

    public void CommandAsync(params string[] args)
    {
        ThrowIfDisposed();
        Check(MpvNative.Command(_ctx, args, async: true), args.Length > 0 ? args[0] : "command");
    }

    /// <summary>
    /// Runs a command and blocks until it completes. Commands such as <c>sub-add</c> do their I/O on an mpv worker
    /// thread, so playback continues meanwhile; call this from a background thread, never from an event handler.
    /// </summary>
    public void Command(params string[] args)
    {
        ThrowIfDisposed();
        Check(MpvNative.Command(_ctx, args), args.Length > 0 ? args[0] : "command");
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        // Wake the event loop; it exits on MPV_EVENT_SHUTDOWN after terminate.
        MpvNative.Command(_ctx, ["quit"]);
        _eventThread.Join(TimeSpan.FromSeconds(3));
        MpvNative.TerminateDestroy(_ctx);
    }

    // mpv key=value lists accept %len%value to embed commas, quotes or equals signs verbatim.
    private static string Escape(string value) => $"%{System.Text.Encoding.UTF8.GetByteCount(value)}%{value}";

    private void SetOptionChecked(string name, string value)
        => Check(MpvNative.SetOptionString(_ctx, name, value), $"option {name}={value}");

    private static void Check(int error, string what)
    {
        if (error < 0)
        {
            throw new InvalidOperationException($"mpv {what}: {MpvNative.DescribeError(error)}");
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    private void Observe()
    {
        MpvNative.ObserveProperty(_ctx, ObserveTimePos, "time-pos", MpvFormat.Double);
        MpvNative.ObserveProperty(_ctx, ObserveDuration, "duration", MpvFormat.Double);
        MpvNative.ObserveProperty(_ctx, ObservePause, "pause", MpvFormat.Flag);
        MpvNative.ObserveProperty(_ctx, ObservePausedForCache, "paused-for-cache", MpvFormat.Flag);
        MpvNative.ObserveProperty(_ctx, ObserveCacheTime, "demuxer-cache-time", MpvFormat.Double);
        MpvNative.ObserveProperty(_ctx, ObserveVolume, "volume", MpvFormat.Double);
        MpvNative.ObserveProperty(_ctx, ObserveMute, "mute", MpvFormat.Flag);
        MpvNative.ObserveProperty(_ctx, ObserveSpeed, "speed", MpvFormat.Double);
        MpvNative.ObserveProperty(_ctx, ObserveEofReached, "eof-reached", MpvFormat.Flag);
        MpvNative.ObserveProperty(_ctx, ObserveCacheBuffering, "cache-buffering-state", MpvFormat.Int64);
        MpvNative.ObserveProperty(_ctx, ObserveSeeking, "seeking", MpvFormat.Flag);
        MpvNative.ObserveProperty(_ctx, ObserveCoreIdle, "core-idle", MpvFormat.Flag);

        // Unavailable while no frame of the current video track has been shown, a number from the first one on.
        MpvNative.ObserveProperty(_ctx, ObserveVideoFlow, "estimated-vf-fps", MpvFormat.Double);

        // Without a format a change is reported without the value.
        MpvNative.ObserveProperty(_ctx, ObserveWindowSize, "osd-dimensions", MpvFormat.None);
    }

    private unsafe void EventLoop()
    {
        double timePos = 0;
        while (true)
        {
            var ev = MpvNative.WaitEvent(_ctx, -1);
            switch (ev->EventId)
            {
                case MpvEventId.Shutdown:
                    return;
                case MpvEventId.PropertyChange:
                    HandleProperty(ev->ReplyUserData, (MpvEventProperty*)ev->Data, ref timePos);
                    break;
                case MpvEventId.StartFile:
                    FileStarted?.Invoke();
                    break;
                case MpvEventId.FileLoaded:
                    FileLoaded?.Invoke();
                    break;
                case MpvEventId.PlaybackRestart:
                    PlaybackRestarted?.Invoke();
                    break;
                case MpvEventId.AudioReconfig:
                    AudioReconfigured?.Invoke();
                    break;
                case MpvEventId.VideoReconfig:
                    VideoReconfigured?.Invoke();
                    break;
                case MpvEventId.EndFile:
                    var end = (MpvEventEndFile*)ev->Data;
                    FileEnded?.Invoke(
                        (EndReason)end->Reason,
                        end->Reason == (int)EndReason.Error ? MpvNative.DescribeError(end->Error) : null);
                    break;
                case MpvEventId.LogMessage:
                    var log = (MpvEventLogMessage*)ev->Data;
                    LogMessage?.Invoke(
                        Marshal.PtrToStringUTF8(log->Prefix) ?? string.Empty,
                        (Marshal.PtrToStringUTF8(log->Text) ?? string.Empty).TrimEnd());
                    break;
            }
        }
    }

    private unsafe void HandleProperty(ulong id, MpvEventProperty* prop, ref double timePos)
    {
        if (id == ObserveVideoFlow)
        {
            var flowing = prop->Format != MpvFormat.None && prop->Data != 0;
            if (flowing != _videoFlowing)
            {
                _videoFlowing = flowing;
                VideoFlowChanged?.Invoke(flowing);
            }
            return;
        }
        if (id == ObserveWindowSize)
        {
            WindowResized?.Invoke();
            return;
        }
        if (prop->Format == MpvFormat.None || prop->Data == 0)
        {
            return;
        }
        switch (id)
        {
            case ObserveTimePos:
                timePos = *(double*)prop->Data;
                PositionChanged?.Invoke(timePos);
                break;
            case ObserveDuration:
                DurationChanged?.Invoke(*(double*)prop->Data);
                break;
            case ObservePause:
                PauseChanged?.Invoke(*(int*)prop->Data != 0);
                break;
            case ObservePausedForCache:
                BufferingChanged?.Invoke(*(int*)prop->Data != 0);
                break;
            case ObserveCacheTime:
                CacheAheadChanged?.Invoke(Math.Max(0, *(double*)prop->Data - timePos));
                break;
            case ObserveVolume:
                VolumeChanged?.Invoke(*(double*)prop->Data);
                break;
            case ObserveMute:
                MuteChanged?.Invoke(*(int*)prop->Data != 0);
                break;
            case ObserveSpeed:
                SpeedChanged?.Invoke(*(double*)prop->Data);
                break;
            case ObserveEofReached:
                EofReachedChanged?.Invoke(*(int*)prop->Data != 0);
                break;
            case ObserveCacheBuffering:
                BufferingProgressChanged?.Invoke((int)*(long*)prop->Data);
                break;
            case ObserveSeeking:
                SeekingChanged?.Invoke(*(int*)prop->Data != 0);
                break;
            case ObserveCoreIdle:
                CoreIdleChanged?.Invoke(*(int*)prop->Data != 0);
                break;
        }
    }
}
