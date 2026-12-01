using System.ComponentModel;
using System.Diagnostics;
using BiliNative.App.Services;
using BiliNative.Network;
using BiliNative.Network.Cdn;
using BiliNative.Network.Models;
using BiliNative.Network.Playback;
using BiliNative.Player;
using Microsoft.UI.Dispatching;
using AppQuality = BiliNative.App.Services.VideoQuality;
using Qn = BiliNative.Network.Models.VideoQuality;

namespace BiliNative.App.Player;

/// <summary>
/// Connects the player view model to the mpv engine: resolves play URLs, picks streams, and mirrors
/// state both ways. mpv events arrive on its own thread and are marshalled to the UI dispatcher.
/// Stream URLs go through <see cref="CdnOptimizer"/>: the best measured node is used at load time, and a stall or
/// stream error moves playback to the next node at the current position. A request with a local file plays that
/// file directly, from where it was last watched on this device.
/// With the quality on 自动 the stream is chosen and changed by <see cref="AutoQuality"/> from what playback shows.
/// A slow feed has two remedies, and only one is used at a time: a lighter stream on the same node when one of at
/// least 720P fits the measured feed, otherwise another node at the same quality; once no node is left, any
/// lighter stream that fits.
/// A change of quality does not reload: every stream of the video is a track of the file mpv plays, so the new
/// one is selected while the audio plays on, and a <see cref="QualityBridge"/> covers the moment the picture of
/// the main player stands still. See the "Stream switch" region.
/// </summary>
internal sealed class PlaybackController : IDisposable
{
    private const string Referer = "https://www.bilibili.com/";
    private const string DamagedFileMessage = "文件损坏，请重新下载";
    private static readonly TimeSpan PositionPushInterval = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan ErrorRecoveryCooldown = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan HealthTick = TimeSpan.FromMilliseconds(500);

    /// <summary>How long opening a video waits for its details when the account last watched another part of it.</summary>
    private static readonly TimeSpan DetailWaitForResume = TimeSpan.FromSeconds(5);

    /// <summary>How often the 「正在加载」 status is decided, and how often its download rate is read while it shows.</summary>
    private static readonly TimeSpan StallTick = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan StallRateInterval = TimeSpan.FromMilliseconds(500);
    private static readonly CdnStallDetectorOptions StallOptions = new();

    /// <summary>Demuxer cache needed before a background CDN benchmark may compete with playback for bandwidth.</summary>
    private const double BenchmarkMinimumCacheSeconds = 10;

    /// <summary>A picture that stands still this long between two consecutive frames is logged as a hitch.</summary>
    private static readonly TimeSpan FrameHitchThreshold = TimeSpan.FromMilliseconds(100);

    /// <summary>How long after super resolution changed a halting picture is still put down to it.</summary>
    private static readonly TimeSpan SuperResolutionSettleTime = TimeSpan.FromSeconds(20);

    /// <summary>A load that never reaches the first frame counts as a stall after this long.</summary>
    private static readonly TimeSpan StartupStallTimeout = TimeSpan.FromSeconds(6);

    /// <summary>A wait on an empty buffer this soon after a seek belongs to the seek, not to a slow host.</summary>
    private static readonly TimeSpan SeekRebufferGrace = TimeSpan.FromSeconds(10);

    /// <summary>Signed stream URLs this close to their deadline are replaced instead of retried on another host.</summary>
    private static readonly TimeSpan PlayUrlExpiryMargin = TimeSpan.FromMinutes(1);

    /// <summary>mpv messages logged per <see cref="MpvLogWindow"/>; a failing stream can repeat them per packet.</summary>
    private const int MpvLogBurst = 20;
    private static readonly TimeSpan MpvLogWindow = TimeSpan.FromSeconds(10);

    /// <summary>A step-up probe reads this many seconds of the target stream, within these bounds, for at most this long.</summary>
    private const double QualityProbeMediaSeconds = 3;
    private const int QualityProbeMinimumBytes = 1024 * 1024;
    private const int QualityProbeMaximumBytes = 8 * 1024 * 1024;
    private static readonly TimeSpan QualityProbeTimeout = TimeSpan.FromSeconds(3);

    /// <summary>Label of the 音量均衡 audio filter, which leaves every other filter of the chain alone.</summary>
    private const string BalanceLabel = "@balance";

    private readonly PlayerViewModel _vm;
    private readonly MpvPlayer _mpv;
    private readonly BiliClient _bili;
    private readonly CdnOptimizer _cdn;
    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _healthTimer;
    private readonly VideoSurface? _surface;
    private readonly QualityBridge? _bridge;
    private readonly List<PlaybackHealthSample> _samples = [];

    /// <summary>Starts of the recent waits on an empty buffer that no seek or load explains.</summary>
    private readonly List<TimeSpan> _rebuffers = [];

    /// <summary>State of the automatic quality mode for the current video.</summary>
    private readonly AutoQualityMonitor _auto = new();

    /// <summary>The video stream loaded last.</summary>
    private DashStream? _playingVideo;

    /// <summary>The video stream <see cref="_route"/> was prepared for.</summary>
    private DashStream? _routeVideo;

    /// <summary>URLs of the streams loaded as tracks of the current file, by <see cref="VariantKey"/>.</summary>
    private readonly Dictionary<string, string> _variantUrls = new(StringComparer.Ordinal);

    /// <summary>The change of stream under way without a reload; null when none is.</summary>
    private StreamSwitch? _switch;

    /// <summary>Another stream was asked for while one was being cut over to; looked at again once that is done.</summary>
    private bool _switchQueued;

    /// <summary>Name of the quality a reload was started for, announced when its first frame shows.</summary>
    private string? _noticeOnFirstFrame;

    /// <summary>After a switch that could not be prepared, the next ones reload until this time.</summary>
    private long _inPlaceBlockedUntil;

    /// <summary>The quality and codec choice of the stream being played, to return to when a switch fails.</summary>
    private int _settledQualityQn;
    private long _superResolutionSettlesAt;

    /// <summary>
    /// Whether a picture that halts or falls behind says something about the stream: not while super resolution
    /// or frame interpolation is on or has just changed, which load the graphics adapter far more than decoding
    /// does and have remedies of their own. The automatic quality would otherwise leave streams this machine plays
    /// well, and remember them as too heavy for it.
    /// </summary>
    private bool StreamAnswersForDevice =>
        _vm.SuperResolutionTarget == 0 && _vm.FrameRateTarget == 0 &&
        Environment.TickCount64 >= Volatile.Read(ref _superResolutionSettlesAt);
    private int _settledCodecMode;

    /// <summary>Counts loads, so that results of work started for an earlier load are dropped.</summary>
    private int _loadSerial;

    /// <summary>When a change of streams at the current position began; 0 when none is under way.</summary>
    private long _switchStartedAt;

    /// <summary>
    /// Set from the moment a change of streams is requested until its load starts: what is observed in between
    /// still describes the old stream and must not trigger a second remedy.
    /// </summary>
    private long _reloadPendingSince;
    private static readonly TimeSpan ReloadPendingTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The load under way is an automatic quality switch on the node already in use. After a step down the feed
    /// is known to be slow, so the first frame gets longer before the node is blamed for its absence.
    /// </summary>
    private bool _qualitySwitchPending;
    private bool _routeIsQualitySwitch;
    private static readonly TimeSpan QualitySwitchStartupTimeout = TimeSpan.FromSeconds(15);

    private CdnPlaybackSession? _route;
    private bool _refreshStarted;
    private bool _recoveryBenchmarkPending;
    private long _bufferingSince;
    private long _rebufferStartedAt;

    /// <summary>Download rate of the demuxer in bytes per second, sampled with the health samples; -1 when unknown.</summary>
    private double _feedRate = -1;
    private long _routeLoadedAt;

    /// <summary>Where the route being played was opened at; playback goes on from there if it fails before its first frame.</summary>
    private double _routeStart;

    /// <summary>Counts the files mpv has started opening; an event carries the count of the file it belongs to.</summary>
    private int _fileGeneration;

    /// <summary>
    /// Events of files up to this count are dropped: a file left for another node before it finished opening still
    /// reports a first frame and its end, which belong to no playback.
    /// </summary>
    private int _staleThroughGeneration = -1;
    private long _lastSeekAt;
    private long _lastSampleAt;
    private bool _isSeeking;
    private bool _frameSinceRouteLoad;

    // What mpv last reported, kept apart from the view model's IsBuffering, which also covers start-up.
    private bool _pausedForCache;
    private bool _coreIdle;
    private bool _atEnd;
    private readonly PlaybackStallIndicator _stall = new();
    private readonly DispatcherQueueTimer _stallTimer;
    private PlaybackStallCause _stallCause;
    private long _stallShownAt;

    /// <summary>The position playback resumes at, announced with the first frame.</summary>
    private double? _resumeNotice;
    private long _rateSampledAt;
    private int _voFrameDrop;

    private (string Bvid, long Cid)? _current;
    private PlayUrlInfo? _playUrl;
    private CancellationTokenSource? _loadCts;
    private bool _syncing;
    private bool _loaded;

    /// <summary>Whether 省电 was in effect when the automatic mode's streams were last built.</summary>
    private bool _savingPower = Tuning.PlaybackTuning.IsSavingPower;

    /// <summary>The 音量均衡 filter mpv's audio chain holds, as given to <c>af add</c>; null when there is none.</summary>
    private string? _balanceFilter;

    /// <summary>The last part whose lack of loudness data was logged.</summary>
    private (string Bvid, long Cid)? _balanceUnmeasured;

    /// <summary>The current part plays from a downloaded file (<see cref="PlayerLaunchRequest.LocalFile"/>).</summary>
    private bool _isLocal;
    private double _position;
    private double _cacheAhead;
    private double _cacheEnd;
    private long _lastPositionPush;

    /// <summary>
    /// Set while the track selected by a stream switch catches up with the audio: when that began, and the
    /// position and speed of playback then. Read on the mpv event thread.
    /// </summary>
    private long _catchUpSince;
    private double _catchUpPosition;
    private double _catchUpSpeed;

    // mpv event thread: arrival of the previous frame, to spot hitches in otherwise steady playback.
    private long _lastFrameAt;
    private double _lastFramePosition;
    private double _frameSpeed = 1;
    private long _playStateChangedAt;
    private long _lastRecovery;
    private long _startTicks;
    private bool _firstFrameLogged;

    // mpv event thread.
    private long _mpvLogWindowStart;
    private int _mpvLogCount;

    // Audio diagnostics: the last hitch (mpv event thread), the last report, and the hosts of the loaded streams.
    private long _lastHitchAt;
    private double _lastHitchMilliseconds;
    private long _lastAudioReportAt;
    private string _routeHosts = "-";

    /// <summary>Audio events closer together than this are one incident and get one report.</summary>
    private static readonly TimeSpan AudioReportInterval = TimeSpan.FromSeconds(2);

    /// <summary>
    /// A report waits this long so that the hitch of a stalled playback loop, whose position event can arrive
    /// after mpv's underrun message, is known when it is written.
    /// </summary>
    private static readonly TimeSpan AudioReportDelay = TimeSpan.FromMilliseconds(400);

    /// <summary>The audio output is set up on every load; a set-up later than this happened during playback.</summary>
    private static readonly TimeSpan AudioSetupWindow = TimeSpan.FromSeconds(5);

    /// <summary>Raised on the UI thread with the cid and play URL whenever a video's streams are fetched for loading.</summary>
    public event Action<long, PlayUrlInfo>? PlayUrlLoaded;

    /// <param name="surface">The window mpv renders into; its cover hosts the bridge of a stream switch.</param>
    public PlaybackController(
        PlayerViewModel vm, MpvPlayer mpv, BiliClient bili, CdnOptimizer cdn, DispatcherQueue dispatcher, VideoSurface? surface = null)
    {
        _vm = vm;
        _mpv = mpv;
        _bili = bili;
        _cdn = cdn;
        _dispatcher = dispatcher;
        _surface = surface;
        _bridge = surface is null
            ? null
            : new QualityBridge(
                mpv, bili.Options.UserAgent, Referer, line => AppLog.Write("quality", "bridge: " + line),
                copiedProperties: Tuning.PlaybackTuning.PictureOptions().Select(o => o.Key));
        _settledQualityQn = vm.QualityQn;
        _settledCodecMode = vm.CodecMode;
        _healthTimer = dispatcher.CreateTimer();
        _healthTimer.Interval = HealthTick;
        _healthTimer.Tick += (_, _) => CheckHealth();
        _stallTimer = dispatcher.CreateTimer();
        _stallTimer.Interval = StallTick;
        _stallTimer.Tick += (_, _) => UpdateStall();

        _mpv.SetHttpHeaders(bili.Options.UserAgent, Referer);
        _mpv.SetVolume(vm.Volume);
        _mpv.SetMute(vm.IsMuted);

        vm.PropertyChanged += OnViewModelChanged;
        Tuning.PlaybackTuning.Changed += OnTuningChanged;
        vm.SeekRequested += seconds =>
        {
            if (_loaded)
            {
                _mpv.Seek(seconds);
                DisturbSwitch(SwitchDisturbance.Seek);
            }
        };

        _mpv.FileStarted += () => Interlocked.Increment(ref _fileGeneration);
        _mpv.PositionChanged += OnPosition;
        _mpv.DurationChanged += d => Post(() => _vm.Duration = d);
        _mpv.PauseChanged += paused =>
        {
            _playStateChangedAt = Stopwatch.GetTimestamp();
            Post(() =>
            {
                _vm.IsPlaying = !paused;
                if (paused)
                {
                    DisturbSwitch(SwitchDisturbance.Pause);
                }
            });
        };
        _mpv.BufferingChanged += buffering =>
        {
            _playStateChangedAt = Stopwatch.GetTimestamp();
            Post(() =>
            {
                _pausedForCache = buffering;
                _vm.IsBuffering = buffering;
                OnBufferingChanged(buffering);
                if (buffering)
                {
                    DisturbSwitch(SwitchDisturbance.Buffering);
                }
            });
        };
        _mpv.SeekingChanged += seeking =>
        {
            _playStateChangedAt = Stopwatch.GetTimestamp();
            Post(() =>
            {
                _isSeeking = seeking;
                _samples.Clear();
                _auto.OnSeek(Environment.TickCount64);
                if (seeking)
                {
                    _lastSeekAt = Environment.TickCount64;
                    DisturbSwitch(SwitchDisturbance.Seek);
                }
            });
        };
        _mpv.CoreIdleChanged += idle => Post(() => _coreIdle = idle);
        _mpv.CacheAheadChanged += ahead =>
        {
            _cacheAhead = ahead;
            _cacheEnd = _position + ahead;
            Post(() => _vm.Buffered = Math.Min(_vm.Duration, _position + _cacheAhead));
        };
        _mpv.VolumeChanged += v => Post(() => _vm.Volume = (int)Math.Round(v));
        _mpv.MuteChanged += m => Post(() => _vm.IsMuted = m);
        _mpv.SpeedChanged += s =>
        {
            _playStateChangedAt = Stopwatch.GetTimestamp();
            var changed = Math.Abs(Volatile.Read(ref _frameSpeed) - s) > 0.001;
            Volatile.Write(ref _frameSpeed, s);
            Post(() =>
            {
                _vm.Speed = s;
                if (changed)
                {
                    DisturbSwitch(SwitchDisturbance.Speed);
                }
            });
        };
        _mpv.VideoFlowChanged += flowing => Post(() => OnVideoFlow(flowing));
        _mpv.PlaybackRestarted += () => PostCurrent(() =>
        {
            if (!_firstFrameLogged && _current is { } current)
            {
                _firstFrameLogged = true;
                AppLog.Write("playback", $"{current.Bvid}/{current.Cid} first frame after {Environment.TickCount64 - _startTicks} ms");
                if (_isLocal)
                {
                    ResolveLocalPicture();
                }
                if (_resumeNotice is { } resumed)
                {
                    _resumeNotice = null;
                    _vm.ShowToast("已为你定位到 " + PlayerFormat.Time(resumed));
                }
            }
            if (_switchStartedAt != 0 && !_frameSinceRouteLoad)
            {
                AppLog.Write("playback", $"stream switch: first frame after {Environment.TickCount64 - _switchStartedAt} ms");
                _switchStartedAt = 0;
            }
            if (!_frameSinceRouteLoad)
            {
                // The frame rate of a track is only known once it is opened, which is after the file is loaded.
                UpdateFrameDropPolicy();
                if (_noticeOnFirstFrame is { } name)
                {
                    _noticeOnFirstFrame = null;
                    _vm.ShowQualityNotice(new QualityNotice(SwitchedText, name));
                }
            }
            _vm.IsVideoReady = true;
            // A restart does not end a wait on an empty buffer, and mpv reports no change when one goes on.
            _vm.IsBuffering = _pausedForCache;
            _frameSinceRouteLoad = true;
            _auto.OnFirstFrame(Environment.TickCount64);
            PushPosition(force: true);
        });
        _mpv.FileLoaded += () => Post(UpdateFrameDropPolicy);
        _mpv.EofReachedChanged += eof => PostCurrent(() =>
        {
            _atEnd = eof;
            if (eof)
            {
                OnEndReached();
            }
        });
        _mpv.FileEnded += (reason, error) =>
        {
            if (reason == EndReason.Error)
            {
                Post(() => OnPlaybackError(error));
            }
        };
        _mpv.LogMessage += OnMpvLog;
        _mpv.AudioReconfigured += () =>
        {
            if (_loaded && Environment.TickCount64 - _routeLoadedAt > AudioSetupWindow.TotalMilliseconds)
            {
                ReportAudioEvent("output set up again", null);
            }
        };
    }

    /// <summary>
    /// Keeps mpv's warnings and errors (dropped connections, HTTP errors, corrupt packets, decoder failures) in the
    /// log, at most <see cref="MpvLogBurst"/> per <see cref="MpvLogWindow"/>.
    /// </summary>
    private void OnMpvLog(string prefix, string text)
    {
        var now = Environment.TickCount64;
        if (now - _mpvLogWindowStart >= MpvLogWindow.TotalMilliseconds)
        {
            if (_mpvLogCount > MpvLogBurst)
            {
                AppLog.Write("mpv", $"{_mpvLogCount - MpvLogBurst} more messages suppressed");
            }
            _mpvLogWindowStart = now;
            _mpvLogCount = 0;
        }
        if (++_mpvLogCount <= MpvLogBurst)
        {
            AppLog.Write("mpv", $"{prefix}: {text}");
        }
        if (AudioEventKind(prefix, text) is { } kind)
        {
            ReportAudioEvent(kind, text);
        }
        if (FailedStreamHost(prefix, text) is { } host)
        {
            Post(() => OnStreamOpenFailed(host));
        }
    }

    /// <summary>The node of a stream mpv could not open (an HTTP error, a refused connection), or null.</summary>
    private static string? FailedStreamHost(string prefix, string text)
    {
        const string FailedToOpen = "Failed to open ";
        if (prefix != "stream" || !text.StartsWith(FailedToOpen, StringComparison.Ordinal))
        {
            return null;
        }
        var url = text[FailedToOpen.Length..].TrimEnd('.');
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? uri.Host
            : null;
    }

    /// <summary>Names the audio problem an mpv warning stands for, or null when the message is about something else.</summary>
    private static string? AudioEventKind(string prefix, string text)
    {
        if (prefix == "cplayer")
        {
            return text.Contains("underrun", StringComparison.OrdinalIgnoreCase) ? "underrun"
                : text.Contains("desynchronisation", StringComparison.Ordinal) ? "A/V desync"
                : null;
        }
        if (prefix.StartsWith("ao", StringComparison.Ordinal))
        {
            return text.Contains("Under-run", StringComparison.Ordinal) ? "device underrun" : "output";
        }
        return prefix is "ad" or "af" or "ffmpeg/audio" || text.Contains("audio PTS", StringComparison.Ordinal) ? "decoding" : null;
    }

    /// <summary>
    /// Writes one line that lets a heard dropout be traced: what mpv reported, where, whether the picture stood
    /// still at the same moment (a stalled playback loop starves the audio output, a starved audio stream or a
    /// device problem leaves the picture alone), the audio format and the hosts of the streams.
    /// </summary>
    private void ReportAudioEvent(string kind, string? message)
    {
        var now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastAudioReportAt) < AudioReportInterval.TotalMilliseconds)
        {
            return;
        }
        Interlocked.Exchange(ref _lastAudioReportAt, now);
        var position = _position;
        var buffered = Math.Max(0, _cacheEnd - position);
        var sinceLoad = (now - _routeLoadedAt) / 1000.0;
        var hosts = _routeHosts;
        _ = Task.Run(async () =>
        {
            await Task.Delay(AudioReportDelay).ConfigureAwait(false);
            try
            {
                var hitchAge = Stopwatch.GetElapsedTime(Volatile.Read(ref _lastHitchAt)).TotalMilliseconds - AudioReportDelay.TotalMilliseconds;
                var picture = Volatile.Read(ref _lastHitchAt) != 0 && Math.Abs(hitchAge) < 1500
                    ? FormattableString.Invariant($"picture stood still {Volatile.Read(ref _lastHitchMilliseconds):0} ms")
                    : "picture steady";
                string P(string name) => _mpv.GetPropertyString(name) ?? "?";
                AppLog.Write("audio", FormattableString.Invariant(
                    $"{kind} at {position:0.0}s, {sinceLoad:0}s after load, {picture}, {buffered:0.0}s buffered, speed {P("speed")}; ") +
                    $"{P("audio-codec-name")} {P("audio-params/samplerate")} Hz {P("audio-params/channel-count")}ch -> {P("current-ao")} {P("audio-out-params/samplerate")} Hz; " +
                    $"hosts {hosts}" + (message is null ? string.Empty : $"; mpv: {message}"));
            }
            catch (ObjectDisposedException)
            {
            }
        });
    }

    /// <summary>Host names of the streams of <paramref name="route"/>, without paths or query strings.</summary>
    private static string DescribeHosts(CdnRoute route)
    {
        static string Host(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && !uri.IsFile ? uri.Host : "local";
        return route.AudioUrl is null ? $"video {Host(route.VideoUrl)}" : $"video {Host(route.VideoUrl)}, audio {Host(route.AudioUrl)}";
    }

    /// <summary>Like <see cref="Post"/>, for an event of the file mpv has open now: dropped once that file was given up.</summary>
    private void PostCurrent(Action action)
    {
        var generation = Volatile.Read(ref _fileGeneration);
        Post(() =>
        {
            if (generation > _staleThroughGeneration)
            {
                action();
            }
        });
    }

    private void Post(Action action) => _dispatcher.TryEnqueue(() =>
    {
        _syncing = true;
        try
        {
            action();
        }
        finally
        {
            _syncing = false;
        }
    });

    private void OnPosition(double seconds)
    {
        if (Volatile.Read(ref _fileGeneration) <= Volatile.Read(ref _staleThroughGeneration))
        {
            return;
        }
        if (Volatile.Read(ref _catchUpSince) is var since && since != 0)
        {
            // A track selected during playback first shows frames from before the playback position while it
            // catches up, and mpv reports their times. Playback itself is where the audio is: the position
            // goes on from where it was, at the playback speed, until the picture is level with it again.
            _lastFrameAt = 0;
            seconds = Math.Max(seconds, _catchUpPosition + Stopwatch.GetElapsedTime(since).TotalSeconds * _catchUpSpeed);
        }
        else
        {
            LogFrameHitch(seconds);
        }
        _position = seconds;
        var now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastPositionPush) < PositionPushInterval.TotalMilliseconds)
        {
            return;
        }
        Interlocked.Exchange(ref _lastPositionPush, now);
        Post(() => PushPosition(force: false));
    }

    /// <summary>
    /// Logs a picture that stood still although playback is steady: nothing paused, sought, buffered or changed
    /// speed since the previous frame, yet more time passed than the position advanced. A late event whose position
    /// advanced by as much is only this thread running behind, so the advance is subtracted. The buffered seconds
    /// tell a starved stream from a stall on this machine.
    /// </summary>
    private void LogFrameHitch(double seconds)
    {
        var now = Stopwatch.GetTimestamp();
        var previousAt = _lastFrameAt;
        var step = seconds - _lastFramePosition;
        _lastFrameAt = now;
        _lastFramePosition = seconds;
        if (previousAt == 0 || _playStateChangedAt >= previousAt || step <= 0 || step > 1)
        {
            return;
        }
        var frozen = Stopwatch.GetElapsedTime(previousAt, now) - TimeSpan.FromSeconds(step / Math.Max(Volatile.Read(ref _frameSpeed), 0.1));
        if (frozen >= FrameHitchThreshold)
        {
            var buffered = Math.Max(0, _cacheEnd - seconds);
            Volatile.Write(ref _lastHitchMilliseconds, frozen.TotalMilliseconds);
            Volatile.Write(ref _lastHitchAt, now);
            if (StreamAnswersForDevice)
            {
                _auto.OnHitch(Environment.TickCount64, buffered);
            }
            AppLog.Write("playback", FormattableString.Invariant(
                $"frame hitch {frozen.TotalMilliseconds:0} ms at {seconds:0.0}s, {buffered:0.0}s buffered"));
        }
    }

    private void PushPosition(bool force)
    {
        if (force)
        {
            _lastPositionPush = Environment.TickCount64;
        }
        _vm.Position = _position;
        _vm.Buffered = Math.Min(_vm.Duration, _position + _cacheAhead);
    }

    #region View model → engine

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }
        switch (e.PropertyName)
        {
            case nameof(PlayerViewModel.Request):
                StopPlayback();
                if (_vm.Request is { LocalFile: { } file } local)
                {
                    StartLocal(local, file);
                }
                else if (_vm.Request is { Cid: > 0 } request)
                {
                    // The feed already knows the cid: resolve the play URL in parallel with the detail request.
                    _ = StartAsync(request.Bvid, request.Cid, request.StartSeconds, startPaused: false, opening: true);
                }
                break;
            case nameof(PlayerViewModel.Detail):
            case nameof(PlayerViewModel.CurrentCid):
                if (_vm.Detail is { } detail && _vm.CurrentCid > 0 && _current != (detail.Bvid, _vm.CurrentCid))
                {
                    _ = StartAsync(detail.Bvid, _vm.CurrentCid, RequestedStart(detail.Bvid, _vm.CurrentCid), startPaused: false, opening: true);
                }
                break;
            case nameof(PlayerViewModel.IsPlaying):
                if (_loaded)
                {
                    if (_vm.IsPlaying)
                    {
                        if (_atEnd)
                        {
                            // Played to the end: playing again starts over, as the web player does.
                            _mpv.Seek(0);
                        }
                        _mpv.Play();
                    }
                    else
                    {
                        _mpv.Pause();
                    }
                }
                break;
            case nameof(PlayerViewModel.Volume):
                _mpv.SetVolume(_vm.Volume);
                break;
            case nameof(PlayerViewModel.IsMuted):
                _mpv.SetMute(_vm.IsMuted);
                break;
            case nameof(PlayerViewModel.Speed):
                _mpv.SetSpeed(_vm.Speed);
                UpdateFrameDropPolicy();
                break;
            case nameof(PlayerViewModel.QualityQn):
            case nameof(PlayerViewModel.CodecMode):
                SwitchStreams();
                break;
            case nameof(PlayerViewModel.SuperResolutionTarget):
            case nameof(PlayerViewModel.IsSwitchingSuperResolution):
            case nameof(PlayerViewModel.FrameRateChoice):
            case nameof(PlayerViewModel.IsSwitchingFrameInterpolation):
                Volatile.Write(ref _superResolutionSettlesAt, Environment.TickCount64 + (long)SuperResolutionSettleTime.TotalMilliseconds);
                break;
            case nameof(PlayerViewModel.AspectMode):
                _mpv.SetProperty("video-aspect-override", _vm.AspectMode switch { 1 => "4:3", 2 => "16:9", _ => "no" });
                break;
            case nameof(PlayerViewModel.IsMirrored):
                _mpv.CommandAsync("vf", _vm.IsMirrored ? "add" : "remove", "@mirror:hflip");
                break;
            case nameof(PlayerViewModel.VolumeBalance):
                ApplyVolumeBalance();
                break;
        }
    }

    #endregion

    #region Volume balance

    /// <summary>Integrated loudness targets, in LUFS, when the play URL names none.</summary>
    private const double StandardLoudnessTarget = -14;
    private const double HighDynamicLoudnessTarget = -24;

    /// <summary>Ceiling for peaks after the gain, in dBTP, when the play URL names none.</summary>
    private const double DefaultPeakCeiling = -1;

    /// <summary>The balance gain never goes beyond this many dB either way.</summary>
    private const double MaxBalanceGain = 20;

    /// <summary>A gain smaller than this, in dB, is inaudible and leaves the audio unfiltered.</summary>
    private const double MinBalanceGain = 0.05;

    /// <summary>
    /// Brings the audio chain in line with 音量均衡 and the loudness the server measured for the current part: a
    /// static gain towards the target of the chosen mode, with a peak limiter when the gain would push peaks over
    /// the ceiling. Called before a part's streams are loaded, so the filter is in place from the first sample,
    /// and whenever the option changes. Parts without measurements (downloaded files, videos the server has not
    /// measured) play unfiltered: real-time loudness normalisers (loudnorm, dynaudnorm) look seconds ahead and
    /// would delay the audio against the picture.
    /// </summary>
    private void ApplyVolumeBalance()
    {
        string? filter = null;
        if (_vm.VolumeBalance != PlaybackSettings.VolumeBalanceOff)
        {
            if (!_isLocal && _playUrl is null)
            {
                // The play URL of the part is still on its way; it applies the option when it arrives.
                return;
            }
            if (!_isLocal && _playUrl?.Loudness is { } loudness)
            {
                filter = BalanceGraph(loudness, _vm.VolumeBalance == PlaybackSettings.VolumeBalanceHighDynamic) is { } graph
                    ? $"{BalanceLabel}:lavfi=[{graph}]"
                    : null;
            }
            else if (_current is { } current && _balanceUnmeasured != current)
            {
                _balanceUnmeasured = current;
                AppLog.Write("audio", $"{current.Bvid}/{current.Cid} has no loudness data, volume balance off");
            }
        }
        if (filter == _balanceFilter)
        {
            return;
        }
        if (_balanceFilter is not null)
        {
            _mpv.CommandAsync("af", "remove", _balanceFilter);
        }
        if (filter is not null)
        {
            _mpv.CommandAsync("af", "add", filter);
        }
        _balanceFilter = filter;
        AppLog.Write("audio", "volume balance " + (filter ?? "off"));
    }

    /// <summary>
    /// The lavfi graph of 音量均衡 for <paramref name="loudness"/>, or null when it would not change the audio.
    /// The gain takes the measured integrated loudness to the target of the mode. When the measured true peak plus
    /// the gain would exceed the ceiling (or the peak is unknown and the gain raises the level), an
    /// <c>alimiter</c> holds sample peaks under it instead of lowering the gain; its 5 ms look-ahead is the only
    /// delay the graph adds. Auto level is off so the limiter never raises the level by itself.
    /// </summary>
    private static string? BalanceGraph(LoudnessInfo loudness, bool highDynamic)
    {
        var target = highDynamic
            ? loudness.HighDynamicTargetIntegrated ?? HighDynamicLoudnessTarget
            : loudness.NormalTargetIntegrated ?? loudness.TargetIntegrated ?? StandardLoudnessTarget;
        var gain = Math.Clamp(target - loudness.MeasuredIntegrated, -MaxBalanceGain, MaxBalanceGain);
        if (Math.Abs(gain) < MinBalanceGain)
        {
            return null;
        }

        var graph = FormattableString.Invariant($"volume={gain:0.##}dB");
        var ceiling = Math.Min(loudness.TargetTruePeak ?? DefaultPeakCeiling, 0);
        var overCeiling = loudness.MeasuredTruePeak is { } peak ? peak + gain > ceiling : gain > 0;
        if (!overCeiling)
        {
            return graph;
        }

        // alimiter takes the limit as a linear amplitude between 0.0625 (-24 dBFS) and 1.
        var limit = Math.Clamp(Math.Pow(10, ceiling / 20), 0.0625, 1);
        return graph + FormattableString.Invariant($",alimiter=limit={limit:0.####}:attack=5:release=50:level=0");
    }

    #endregion

    #region Loading

    /// <summary>The start position of the request when it asked for this part, or for the first part without naming it.</summary>
    private double RequestedStart(string bvid, long cid) =>
        _vm.Request is { } request && request.Bvid == bvid && (request.Cid == cid || request.Cid == 0) ? request.StartSeconds : 0;

    private void StopPlayback()
    {
        _loadCts?.Cancel();
        _current = null;
        _playUrl = null;
        _loaded = false;
        _isLocal = false;
        _vm.IsPlayingLocalFile = false;
        _vm.LocalQuality = null;
        _position = _cacheAhead = _cacheEnd = 0;
        _playingVideo = null;
        _routeHosts = "-";
        _routeVideo = null;
        _variantUrls.Clear();
        if (AbortSwitch() is not null || _noticeOnFirstFrame is not null)
        {
            _noticeOnFirstFrame = null;
            _vm.ShowQualityNotice(null);
        }
        _switchStartedAt = _reloadPendingSince = 0;
        _loadSerial++;
        _auto.ResetPlayback();
        _vm.AutoQualityQn = 0;
        _healthTimer.Stop();
        _stallTimer.Stop();
        _stall.Reset();
        _resumeNotice = null;
        _pausedForCache = _atEnd = false;
        _vm.IsStalled = false;
        ReleaseRoute();
        _mpv.Stop();
    }

    private void ReleaseRoute()
    {
        _route?.Dispose();
        _route = null;
        _samples.Clear();
        _rebuffers.Clear();
        _refreshStarted = false;
        _recoveryBenchmarkPending = false;
    }

    /// <summary>
    /// Plays a downloaded file as-is: no play URL, node selection, health checks or stream switching. The part stays
    /// current, so the details loading online do not start a stream for it.
    /// </summary>
    private void StartLocal(PlayerLaunchRequest request, string path)
    {
        _current = (request.Bvid, request.Cid);
        _isLocal = true;
        _vm.IsPlayingLocalFile = true;
        // A file without a quality in its record is named, and what super resolution it allows is known, from its
        // first frame.
        _vm.LocalQuality = KnownQualityName(request.LocalQuality) is { } name ? new AppQuality(request.LocalQuality, name, false) : null;
        _vm.SuperResolutionSourceQn = 0;
        _vm.SuperResolutionSourceHeight = 0;
        _vm.SuperResolutionTarget = 0;
        _startTicks = Environment.TickCount64;
        _firstFrameLogged = false;

        // The view model resets its playback state right after publishing the request; load once that has run.
        _dispatcher.TryEnqueue(() =>
        {
            if (!_isLocal || !ReferenceEquals(_vm.Request, request))
            {
                return;
            }
            if (!File.Exists(path))
            {
                AppLog.Write("playback", $"{request.Bvid}/{request.Cid} local file missing");
                _vm.ShowToast(DamagedFileMessage);
                return;
            }
            var start = LocalStart(request);
            AppLog.Write("playback", FormattableString.Invariant($"{request.Bvid}/{request.Cid} load local file at {start:F0} s"));
            _vm.IsBuffering = true;
            _loaded = true;
            ApplyVolumeBalance();
            _mpv.Load(new MediaSource(path, null, start, request.Title));
            _vm.IsPlaying = true;
        });
    }

    /// <summary>
    /// Where a downloaded part starts: the request's own position, else where it was last watched on this device,
    /// with the same edge rules as the account's history.
    /// </summary>
    private double LocalStart(PlayerLaunchRequest request)
    {
        var record = LocalWatchProgress.Get(request.Bvid, request.Cid);
        var plan = PlaybackResume.Decide(
            request.StartSeconds, partChosen: true, request.Cid, request.Cid,
            (long)((record?.PositionSeconds ?? 0) * 1000), record?.DurationSeconds ?? 0);
        if (plan.Action == ResumeAction.Resume)
        {
            _resumeNotice = plan.StartSeconds;
        }
        return plan.Action is ResumeAction.Resume or ResumeAction.FromRequest ? plan.StartSeconds : 0;
    }

    /// <param name="opening">
    /// The part is being opened, not loaded again: without a start position of its own it goes on from where the
    /// account last watched the video. Loading again (another quality, another node, a fresh address) keeps the
    /// position playback has reached.
    /// </param>
    private async Task StartAsync(string bvid, long cid, double start, bool startPaused, bool opening = false)
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        _current = (bvid, cid);
        _vm.IsBuffering = true;
        _startTicks = Environment.TickCount64;
        _firstFrameLogged = false;
        try
        {
            var playUrl = await _bili.Player.GetPlayUrlAsync(
                new PlayUrlRequest
                {
                    Bvid = bvid,
                    Cid = cid,
                    Quality = Qn.K8,
                    TryLook = !_bili.Session.IsAuthenticated,
                },
                cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }
            if (opening)
            {
                var plan = PlaybackResume.Decide(
                    start, _vm.Request?.KeepPart == true, cid, playUrl.LastPlayCid, playUrl.LastPlayTimeMilliseconds,
                    playUrl.TimeLengthMilliseconds / 1000.0);
                AppLog.Write("playback", FormattableString.Invariant(
                    $"{bvid}/{cid} last watched {playUrl.LastPlayCid} at {playUrl.LastPlayTimeMilliseconds} ms: {plan.Action}"));
                if (plan.Action == ResumeAction.SwitchPart && await SwitchToWatchedPartAsync(bvid, plan.Cid, cts.Token))
                {
                    // The change of part starts playback again, which decides the position within that part.
                    return;
                }
                if (cts.IsCancellationRequested)
                {
                    return;
                }
                if (plan.Action == ResumeAction.Resume)
                {
                    start = plan.StartSeconds;
                    _resumeNotice = start;
                }
            }
            _playUrl = playUrl;
            ApplyVolumeBalance();
            PlayUrlLoaded?.Invoke(cid, playUrl);
            AppLog.Write("playback", $"{bvid}/{cid} play url after {Environment.TickCount64 - _startTicks} ms");
            ApplyQualities(playUrl);
            ResolveSuperResolution(playUrl, opening);
            await ResolveAutoQualityAsync(playUrl, cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }
            await LoadAsync(playUrl, start, startPaused, cts.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            // The task is not awaited: a failure that is not a network one would otherwise leave the video loading
            // forever without a trace.
            if (ex is not (BiliApiException or HttpRequestException))
            {
                AppLog.Write("playback", $"{bvid}/{cid} start failed: {ex}");
            }
            if (!cts.IsCancellationRequested)
            {
                _vm.IsBuffering = false;
                DropPendingNotice();
                _vm.ShowToast("视频加载失败，请稍后重试");
            }
        }
    }

    /// <summary>
    /// Moves the video to the part the account last watched. The parts are known once the details have loaded,
    /// which happens alongside the play URL; false when they do not arrive in time or do not list the part.
    /// </summary>
    private async Task<bool> SwitchToWatchedPartAsync(string bvid, long cid, CancellationToken token)
    {
        var deadline = Environment.TickCount64 + (long)DetailWaitForResume.TotalMilliseconds;
        while (_vm.Detail is null && Environment.TickCount64 < deadline)
        {
            await Task.Delay(50, token);
        }
        return _vm.Detail is { } detail && detail.Bvid == bvid && _vm.ResumePart(cid);
    }

    /// <param name="keepHost">CDN node to stay on when only the streams change.</param>
    private async Task LoadAsync(PlayUrlInfo playUrl, double start, bool startPaused, CancellationToken token, string? keepHost = null)
    {
        var video = PickVideo(playUrl);
        _playingVideo = video;
        if (video is null)
        {
            ReleaseRoute();
            if (ProgressiveUrl(playUrl) is { } progressive)
            {
                // Some videos are only issued as progressive MP4 (durl); play them as-is without node selection.
                AppLog.Write("playback", $"load progressive qn={playUrl.Quality} format={playUrl.Format} segments={playUrl.ProgressiveSegments.Count} host={new Uri(playUrl.ProgressiveSegments[0].Url).Host}");
                _loaded = true;
                PlayRoute(new CdnRoute { Host = string.Empty, VideoUrl = progressive, IsOrigin = true }, start, startPaused);
                return;
            }
            AppLog.Write("playback", $"no playable stream (format={playUrl.Format})");
            _vm.IsBuffering = false;
            DropPendingNotice();
            _vm.ShowToast("暂无可播放的视频流");
            return;
        }
        var audio = PickAudio(playUrl);
        ReleaseRoute();

        CdnPlaybackSession? route = null;
        try
        {
            route = await _cdn.PrepareAsync(video, audio, playUrl, token, keepHost);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            // Node selection is an optimisation: any failure plays the issued URLs unchanged.
            AppLog.Write("cdn", $"prepare failed, using issued URLs: {ex.Message}");
        }
        if (token.IsCancellationRequested)
        {
            route?.Dispose();
            return;
        }

        _route = route;
        _routeVideo = video;
        var target = route?.Current ?? new CdnRoute { Host = new Uri(video.BaseUrl).Host, VideoUrl = video.BaseUrl, AudioUrl = audio?.BaseUrl, IsOrigin = true };
        AppLog.Write("playback", $"load qn={video.Id} codec={video.CodecId} {video.Width}x{video.Height} audio={audio?.Id} host={target.Host} cdn={route?.Decision} in {route?.PrepareElapsed.TotalMilliseconds:0} ms");
        _loaded = true;
        PlayRoute(target, start, startPaused);
        _healthTimer.Start();
    }

    private void PlayRoute(CdnRoute route, double start, bool startPaused)
    {
        _routeLoadedAt = Environment.TickCount64;
        _routeStart = start;
        _frameSinceRouteLoad = false;
        _stallTimer.Start();
        _bufferingSince = 0;
        _rebufferStartedAt = 0;
        Volatile.Write(ref _feedRate, -1);
        _samples.Clear();
        _rebuffers.Clear();
        _loadSerial++;
        _reloadPendingSince = 0;
        _routeIsQualitySwitch = _qualitySwitchPending;
        _qualitySwitchPending = false;
        if (AbortSwitch() is { } interrupted)
        {
            // The reload takes over the switch that was under way: it opens the stream that one was heading for.
            _playingVideo = interrupted.Target;
            _noticeOnFirstFrame = interrupted.Name;
        }
        _settledQualityQn = _vm.QualityQn;
        _settledCodecMode = _vm.CodecMode;
        _auto.OnLoad(_routeLoadedAt);
        _routeHosts = DescribeHosts(route);
        _mpv.Load(BuildSource(route, start, startPaused));
        if (!startPaused)
        {
            _vm.IsPlaying = true;
        }
    }

    /// <summary>
    /// What mpv is given to play <paramref name="route"/>. A DASH video is loaded with every stream the play URL
    /// offers as a track, each on the node of the route, so that the quality can change without a reload; only the
    /// track being played is opened.
    /// </summary>
    private MediaSource BuildSource(CdnRoute route, double start, bool startPaused)
    {
        _variantUrls.Clear();
        var duration = _playUrl is null ? 0 : _playUrl.TimeLengthMilliseconds > 0 ? _playUrl.TimeLengthMilliseconds / 1000.0 : _playUrl.DashDurationSeconds;
        if (_playUrl is not { Videos.Count: > 0 } playUrl || _playingVideo is not { } playing || string.IsNullOrEmpty(route.Host) || duration <= 0)
        {
            return new MediaSource(route.VideoUrl, route.AudioUrl, start, _vm.Title, startPaused);
        }

        var variants = new List<VideoVariant>(playUrl.Videos.Count);
        foreach (var video in playUrl.Videos)
        {
            var key = VariantKey(video);
            if (_variantUrls.ContainsKey(key))
            {
                continue;
            }
            var url = SameStream(video, playing) && ReferenceEquals(_routeVideo, playing)
                ? route.VideoUrl
                : CdnUrl.ResolveForHost(video, route.Host) ?? video.BaseUrl;
            _variantUrls[key] = url;
            variants.Add(new VideoVariant(key, url, CodecName(video.CodecId), video.Width, video.Height));
        }
        if (!_variantUrls.TryGetValue(VariantKey(playing), out var selected))
        {
            _variantUrls.Clear();
            return new MediaSource(route.VideoUrl, route.AudioUrl, start, _vm.Title, startPaused);
        }
        return new MediaSource(selected, route.AudioUrl, start, _vm.Title, startPaused) { Variants = variants, DurationSeconds = duration };
    }

    private static string VariantKey(DashStream video) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"q{video.Id}c{video.CodecId}");

    private static bool SameStream(DashStream a, DashStream b) => a.Id == b.Id && a.CodecId == b.CodecId;

    private static string CodecName(int codecId) => codecId switch
    {
        VideoCodec.Hevc => "hevc",
        VideoCodec.Av1 => "av1",
        _ => "h264",
    };

    /// <summary>
    /// VO frame dropping stays off by default (see MpvPlayer), but when the stream needs more frames per second than
    /// the display shows — high frame rate content at increased speed — dropping is the only way to stay in sync with
    /// the audio, so it is enabled for as long as that holds.
    /// </summary>
    private void UpdateFrameDropPolicy()
    {
        var speed = _vm.Speed;
        _ = Task.Run(() =>
        {
            try
            {
                // A track of a file made of several streams states no frame rate; the measured one stands in.
                var fps = _mpv.GetPropertyDouble("container-fps") ?? _mpv.GetPropertyDouble("estimated-vf-fps") ?? 0;
                var display = _mpv.GetPropertyDouble("display-fps") ?? 0;
                var drop = fps > 0 && display > 0 && fps * speed > display * 1.05;
                if (Interlocked.Exchange(ref _voFrameDrop, drop ? 1 : 0) != (drop ? 1 : 0))
                {
                    _mpv.SetProperty("framedrop", drop ? "vo" : "no");
                    AppLog.Write("playback", FormattableString.Invariant($"framedrop={(drop ? "vo" : "no")} ({fps:0.##} fps x {speed:0.##} vs {display:0.##} Hz)"));
                }
            }
            catch (ObjectDisposedException)
            {
            }
        });
    }

    /// <summary>
    /// Quality or codec changed by the user: change to the matching stream at the current position. Returning to
    /// 自动 carries on with the stream being played when the automatic mode may choose it.
    /// </summary>
    private void SwitchStreams()
    {
        if (_isLocal || _playUrl is not { } playUrl || !_loaded || _current is null)
        {
            return;
        }
        SyncAutoMode(playUrl);
        if (PickVideo(playUrl) is { } pick && _playingVideo is { } playing && SameStream(pick, playing))
        {
            // Back on the stream being played: a switch still being prepared is dropped, one already cutting over
            // is switched back from once it is done.
            if (_switch is { Committed: true })
            {
                _switchQueued = true;
            }
            else if (_switch is { } pending)
            {
                CancelSwitch(pending);
                _vm.ShowQualityNotice(null);
            }
            return;
        }
        ChangeStream(auto: false, keepHost: null, autoFrom: null);
    }

    /// <summary>Hands the choice of stream to the automatic mode, or takes it away, as the quality setting says.</summary>
    private void SyncAutoMode(PlayUrlInfo playUrl)
    {
        if (_vm.QualityQn == 0 && playUrl.Videos.Count > 0)
        {
            var candidates = _auto.Candidates = BuildAutoCandidates(playUrl);
            _auto.Current = candidates.FirstOrDefault(c => c.Qn == _playingVideo?.Id) ??
                AutoQuality.ChooseInitial(candidates, _vm.AutoQualityPreference, AutoQualityStore.Current.StartEstimate(_route?.Current.Host), null).Pick;
        }
        else
        {
            _auto.Current = null;
        }
        _vm.AutoQualityQn = _auto.Current?.Qn ?? 0;
    }

    private void ReloadStreams(string? keepHost)
    {
        if (_playUrl is not { } playUrl || _current is not { } current)
        {
            return;
        }
        var paused = !_vm.IsPlaying;
        _switchStartedAt = _reloadPendingSince = Environment.TickCount64;
        if (playUrl.ExpiresAt is { } expires && expires - DateTimeOffset.UtcNow < TimeSpan.FromMinutes(5))
        {
            _ = StartAsync(current.Bvid, current.Cid, _position, paused);
            return;
        }
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        _ = LoadAsync(playUrl, _position, paused, cts.Token, keepHost);
    }

    /// <summary>播放策略: 0 default (AVC first for the widest hardware decode support), 1 AV1, 2 HEVC, 3 AVC.</summary>
    private int[] CodecOrder() => _vm.CodecMode switch
    {
        1 => [VideoCodec.Av1, VideoCodec.Hevc, VideoCodec.Avc],
        2 => [VideoCodec.Hevc, VideoCodec.Avc, VideoCodec.Av1],
        _ => [VideoCodec.Avc, VideoCodec.Hevc, VideoCodec.Av1],
    };

    private DashStream? PickVideo(PlayUrlInfo playUrl)
    {
        if (playUrl.Videos.Count == 0)
        {
            return null;
        }
        if (_vm.QualityQn == 0 && _auto.Current is { } auto &&
            playUrl.Videos.FirstOrDefault(v => v.Id == auto.Qn && v.CodecId == auto.CodecId) is { } chosen)
        {
            return chosen;
        }
        var available = playUrl.Videos.Select(v => v.Id).Distinct().ToList();
        var target = _vm.QualityQn != 0 && available.Contains(_vm.QualityQn) ? _vm.QualityQn : available.Max();
        var candidates = playUrl.Videos.Where(v => v.Id == target).ToList();
        foreach (var codec in CodecOrder())
        {
            if (candidates.FirstOrDefault(v => v.CodecId == codec) is { } match)
            {
                return match;
            }
        }
        return candidates[0];
    }

    /// <summary>A single durl segment as its URL; several joined into one timeline with an mpv EDL.</summary>
    private static string? ProgressiveUrl(PlayUrlInfo playUrl)
    {
        var segments = playUrl.ProgressiveSegments.OrderBy(s => s.Order).ToList();
        if (segments.Count <= 1)
        {
            return segments.FirstOrDefault()?.Url;
        }
        var parts = segments.Select(s => FormattableString.Invariant(
            $"%{System.Text.Encoding.UTF8.GetByteCount(s.Url)}%{s.Url},length={s.LengthMilliseconds / 1000.0}"));
        return "edl://" + string.Join(';', parts);
    }

    private static DashStream? PickAudio(PlayUrlInfo playUrl)
        => playUrl.Audios.OrderByDescending(a => a.Bandwidth).FirstOrDefault();

    /// <summary>
    /// Says whether the video is offered super resolution and, when it is being opened, what the choice made for
    /// earlier videos comes to for it: a height it offers with its best quality, the tier above whatever the
    /// automatic mode plays, or none, which hands the quality to the automatic mode.
    /// </summary>
    private void ResolveSuperResolution(PlayUrlInfo playUrl, bool opening)
    {
        var best = playUrl.Videos.Count > 0 ? playUrl.Videos.Max(v => v.Id) : 0;
        var offered = Tuning.SuperResolutionLadder.IsEligible(best);
        _vm.SuperResolutionSourceQn = offered ? best : 0;
        _vm.SuperResolutionSourceHeight = offered ? Tuning.SuperResolutionLadder.Height(best) : 0;
        // With the button off the choice is only kept for when it is turned on again.
        if (!opening || _vm.SuperResolutionChoice == 0 || !_vm.IsSuperResolutionMenuOn)
        {
            return;
        }
        var target = _vm.CarriedSuperResolution(_vm.SuperResolutionSourceHeight);
        _vm.SuperResolutionTarget = target;
        _vm.QualityQn = target > 0 ? best : 0;
    }

    /// <summary>
    /// A downloaded file comes without a list of qualities: its first frame says how large its picture is, which
    /// names its quality when its record does not, and with that whether super resolution is offered for it (not
    /// for one of 4K, nor for an HDR one) and what the choice made for earlier videos comes to.
    /// </summary>
    private void ResolveLocalPicture()
    {
        var request = _vm.Request;
        _ = Task.Run(() =>
        {
            try
            {
                // The cover an audio export carries is shown as a still picture; it has no quality to name or enlarge.
                var still = _mpv.GetPropertyString("current-tracks/video/image") == "yes";
                var width = still ? 0 : (int)(_mpv.GetPropertyDouble("video-params/w") ?? 0);
                var height = still ? 0 : (int)(_mpv.GetPropertyDouble("video-params/h") ?? 0);
                var named = _mpv.GetPropertyString("video-params/gamma") is "pq" or "hlg" ? 0 : Tuning.SuperResolutionLadder.Height(width, height);
                Post(() =>
                {
                    if (!_isLocal || !ReferenceEquals(_vm.Request, request))
                    {
                        return;
                    }
                    if (_vm.LocalQuality is null && width > 0 && height > 0)
                    {
                        _vm.LocalQuality = new AppQuality(0, PictureQualityName(width, height), false);
                    }
                    _vm.SuperResolutionSourceHeight = named;
                    if (_vm.SuperResolutionChoice != 0)
                    {
                        _vm.SuperResolutionTarget = _vm.CarriedSuperResolution(named);
                    }
                });
            }
            catch (ObjectDisposedException)
            {
            }
        });
    }

    /// <summary>
    /// A stall while a quality is being enlarged to a chosen height: the next lighter resolution takes over, with
    /// the height kept where that is still within reach of it, lowered where it is not, and the viewer is told.
    /// False when there is nothing lighter.
    /// </summary>
    private bool TryStepDownSuperResolution(string reason)
    {
        if (_vm.SuperResolutionTarget <= 0 || _vm.QualityQn == 0 || _playUrl is not { } playUrl || _switch is not null)
        {
            return false;
        }
        var height = Tuning.SuperResolutionLadder.Height(_playingVideo?.Id ?? _vm.QualityQn);
        var lighter = playUrl.Videos
            .Select(v => (Qn: v.Id, Height: Tuning.SuperResolutionLadder.Height(v.Id)))
            .Where(v => v.Height > 0 && v.Height < height)
            .OrderByDescending(v => v.Height).ThenBy(v => v.Qn)
            .FirstOrDefault();
        if (lighter.Qn == 0)
        {
            return false;
        }
        var targets = Tuning.SuperResolutionLadder.Targets(lighter.Height, _vm.DisplayShortSide);
        var target = targets.Where(t => t <= _vm.SuperResolutionTarget).DefaultIfEmpty(0).Max();
        AppLog.Write("quality", FormattableString.Invariant(
            $"super resolution {_vm.SuperResolutionTarget}P from {height}P -> {target}P from {lighter.Height}P: {reason}{FeedSuffix()}"));
        _vm.SuperResolutionTarget = target;
        _vm.QualityQn = lighter.Qn;
        _vm.ShowToast(target > 0
            ? $"网络较慢，已改为从 {lighter.Height}P 超分到 {target}P"
            : $"网络较慢，已切换到 {lighter.Height}P 并关闭超分");
        _bufferingSince = _bufferingSince > 0 ? Environment.TickCount64 : 0;
        _samples.Clear();
        _rebuffers.Clear();
        return true;
    }

    private void ApplyQualities(PlayUrlInfo playUrl)
    {
        var available = playUrl.Videos.Select(v => v.Id).ToHashSet();
        var qualities = playUrl.AcceptQualities
            .Select(q => new AppQuality(q.Quality, PlayerQualityName(q.Quality, q.Description), !available.Contains(q.Quality)))
            .ToList();
        _vm.ApplyQualities(qualities);
    }

    private static string PlayerQualityName(int qn, string fallback) => KnownQualityName(qn) ?? fallback;

    /// <summary>
    /// The name a picture of <paramref name="width"/>×<paramref name="height"/> goes by among the qualities, for a
    /// downloaded file whose record does not say which it was saved in.
    /// </summary>
    private static string PictureQualityName(int width, int height)
    {
        if (Tuning.SuperResolutionLadder.Height(width, height) is > 0 and var named)
        {
            return $"{named}P";
        }
        // Encoders round the sides up to whole blocks.
        var shortSide = Math.Min(width, height);
        return shortSide <= 2160 + 8 ? "4K" : shortSide <= 4320 + 8 ? "8K" : $"{shortSide}P";
    }

    private static string? KnownQualityName(int qn) => qn switch
    {
        Qn.K8 => "8K 超高清",
        Qn.DolbyVision => "杜比视界",
        Qn.HdrVivid => "HDR Vivid",
        Qn.Hdr => "HDR 真彩",
        Qn.K4 => "4K 超清",
        Qn.P1080F60 => "1080P 60帧",
        Qn.P1080Plus => "1080P 高码率",
        Qn.AiRepair => "智能修复",
        Qn.P1080 => "1080P 高清",
        Qn.P720F60 => "720P 60帧",
        Qn.P720 => "720P 准高清",
        Qn.P480 => "480P 标清",
        Qn.P360 => "360P 流畅",
        Qn.P240 => "240P 极速",
        _ => null,
    };

    #endregion

    #region Automatic quality

    /// <summary>
    /// The streams the automatic mode may choose, leaving out what this machine failed to decode recently and,
    /// while 省电 is in effect, 60 fps and anything above 1080P.
    /// </summary>
    private List<QualityCandidate> BuildAutoCandidates(PlayUrlInfo playUrl)
    {
        var store = AutoQualityStore.Current;
        return Tuning.PlaybackTuning.IsSavingPower
            ? QualityLadder.Candidates(playUrl, CodecOrder(), c => store.IsAvoided(c) || !QualityLadder.SuitsPowerSaving(c))
            : QualityLadder.Candidates(playUrl, CodecOrder(), store.IsAvoided);
    }

    /// <summary>
    /// Follows 省电 coming into effect or ending while a video plays on 自动: a stream 省电 leaves out gives way to
    /// the best that remains at once, and once 省电 ends the automatic mode may step up again as usual.
    /// </summary>
    private void OnTuningChanged()
    {
        var saving = Tuning.PlaybackTuning.IsSavingPower;
        if (saving == _savingPower)
        {
            return;
        }
        _savingPower = saving;
        if (_isLocal || !_loaded || _vm.QualityQn != 0 || _playUrl is not { Videos.Count: > 0 } playUrl)
        {
            return;
        }
        var candidates = _auto.Candidates = BuildAutoCandidates(playUrl);
        if (!saving || _auto.Current is not { } current || candidates.Any(c => c.Qn == current.Qn) ||
            _switch is not null || ReloadPending(Environment.TickCount64) ||
            QualityLadder.Best(candidates, _vm.AutoQualityPreference) is not { } target)
        {
            return;
        }
        ApplyAutoSwitch(target, "power saving", device: false);
    }

    /// <summary>
    /// With the quality on 自动, chooses the stream to start a video with from the throughput measured at earlier
    /// starts. A reload of the video being played keeps its stream.
    /// </summary>
    private async Task ResolveAutoQualityAsync(PlayUrlInfo playUrl, CancellationToken token)
    {
        if (_vm.QualityQn != 0 || playUrl.Videos.Count == 0)
        {
            _auto.Current = null;
            _vm.AutoQualityQn = 0;
            return;
        }
        var candidates = _auto.Candidates = BuildAutoCandidates(playUrl);
        if (_auto.Current is { } playing && candidates.FirstOrDefault(c => c.Qn == playing.Qn) is { } same)
        {
            _auto.Current = same;
            return;
        }

        CdnAutoBest? node = null;
        try
        {
            node = await _cdn.GetAutoBestAsync(token);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Without the node's history the start is simply conservative.
        }
        if (token.IsCancellationRequested)
        {
            return;
        }
        var (pick, reason) = AutoQuality.ChooseInitial(
            candidates, _vm.AutoQualityPreference, AutoQualityStore.Current.StartEstimate(node?.Host), node?.Mbps);
        _auto.Current = pick;
        _vm.AutoQualityQn = pick?.Qn ?? 0;
        if (pick is not null)
        {
            AppLog.Write("quality", FormattableString.Invariant(
                $"auto start {QualityLabel(pick)} ({pick.Mbps:0.0} Mbps) of {string.Join('/', candidates.OrderByDescending(c => c.Mbps).Select(QualityLabel))}: {reason}"));
        }
    }

    /// <summary>Takes in a health sample and acts on what the automatic mode decides from it.</summary>
    private void OnPlayerStats(PlayerStats stats)
    {
        if (!_loaded || _isLocal || _vm.QualityQn != 0 || _auto.Current is null || _route is not { } route || _switch is not null)
        {
            // While a switch is under way the figures describe a stream the mode has already left.
            return;
        }
        var now = Environment.TickCount64;
        var cachedToEnd = _vm.Duration > 0 && _cacheEnd >= _vm.Duration - 1;
        if (!StreamAnswersForDevice)
        {
            stats = stats with { AvSyncSeconds = 0, DroppedFrames = 0 };
        }
        _auto.AddSample(now, stats, Math.Max(0, _cacheEnd - _position), cachedToEnd, _vm.Speed, _voFrameDrop != 0);
        if (_auto.TakeStartSample(now) is { } start)
        {
            AutoQualityStore.Current.RecordStart(route.Current.Host, start);
            AppLog.Write("quality", FormattableString.Invariant($"start throughput {start:0.0} Mbps on {route.Current.Host}"));
        }
        DecideAutoQuality(route);
    }

    private bool ReloadPending(long now) =>
        _reloadPendingSince != 0 && now - _reloadPendingSince < ReloadPendingTimeout.TotalMilliseconds;

    private void DecideAutoQuality(CdnPlaybackSession route)
    {
        if (ReloadPending(Environment.TickCount64) || _switch is not null)
        {
            return;
        }
        var inputs = _auto.BuildInputs(
            Environment.TickCount64, _vm.AutoQualityPreference, _vm.Speed, _vm.IsPlaying, _isSeeking, _lastSeekAt,
            _vm.Duration > 0 ? _vm.Duration - _position : double.MaxValue, route.Mode == CdnMode.Auto);
        if (inputs is null)
        {
            return;
        }
        var decision = AutoQuality.Decide(inputs);
        if (decision.Target is not { } target)
        {
            return;
        }
        if (decision.Action == AutoQualityAction.Switch)
        {
            ApplyAutoSwitch(target, decision.Reason, decision.Device);
        }
        else if (decision.Action == AutoQualityAction.Probe)
        {
            _ = ProbeQualityAsync(route, target, decision.Reason);
        }
    }

    /// <summary>Moves the automatic mode to <paramref name="target"/>: same position, same CDN node.</summary>
    private void ApplyAutoSwitch(QualityCandidate target, string reason, bool device)
    {
        if (_auto.Current is not { } from || _playUrl is not { } playUrl)
        {
            return;
        }
        if (device)
        {
            // Remember what this machine could not decode, so later videos do not start with it.
            AutoQualityStore.Current.RecordStrike(from);
            _auto.Candidates = BuildAutoCandidates(playUrl);
        }
        _auto.OnSwitch(target, down: device || target.Mbps < from.Mbps, device, Environment.TickCount64);
        _vm.AutoQualityQn = target.Qn;
        AppLog.Write("quality", $"auto {QualityLabel(from)} -> {QualityLabel(target)}: {reason}");
        ChangeStream(auto: true, _route?.Current.Host, from);
    }

    /// <summary>
    /// Before stepping up, reads a few seconds' worth of the target stream from the node being played, around the
    /// current position: the feed of the current stream cannot show what a full buffer hides, nor how the node
    /// serves another file.
    /// </summary>
    private async Task ProbeQualityAsync(CdnPlaybackSession route, QualityCandidate target, string reason)
    {
        if (_playUrl?.Videos.FirstOrDefault(v => v.Id == target.Qn && v.CodecId == target.CodecId) is not { } stream ||
            !_auto.TryBeginProbe(Environment.TickCount64))
        {
            return;
        }
        var serial = _loadSerial;
        var bytes = (int)Math.Clamp(target.Mbps * 1_000_000 / 8 * QualityProbeMediaSeconds, QualityProbeMinimumBytes, QualityProbeMaximumBytes);
        double? mbps = null;
        try
        {
            mbps = await route.ProbeStreamAsync(stream, _position, bytes, QualityProbeTimeout);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Write("quality", $"probe failed: {ex.Message}");
        }
        if (serial != _loadSerial || !ReferenceEquals(route, _route))
        {
            return;
        }
        _auto.OnProbeResult(target, mbps, Environment.TickCount64);
        AppLog.Write("quality", FormattableString.Invariant(
            $"probe {QualityLabel(target)} ({target.Mbps:0.0} Mbps) on {route.Current.Host}: {(mbps is { } rate ? $"{rate:0.0} Mbps" : "failed")} ({reason})"));
        if (_loaded && _vm.QualityQn == 0)
        {
            DecideAutoQuality(route);
        }
    }

    /// <summary>
    /// A stall the CDN layer is about to answer with another node: with the quality on 自动, a feed below the
    /// bitrate that still carries a lighter stream (of at least 720P while nodes remain) makes that stream the
    /// remedy instead (see <see cref="AutoQuality.StallStepDown"/>).
    /// </summary>
    private bool TryStepDownOnStall(CdnPlaybackSession route, string reason)
    {
        if (_vm.QualityQn != 0 || _auto.BuildInputs(
                Environment.TickCount64, _vm.AutoQualityPreference, _vm.Speed, _vm.IsPlaying, _isSeeking, _lastSeekAt,
                _vm.Duration > 0 ? _vm.Duration - _position : double.MaxValue, route.Mode == CdnMode.Auto) is not { } inputs ||
            AutoQuality.StallStepDown(inputs) is not { } target)
        {
            return false;
        }
        ApplyAutoSwitch(target, FormattableString.Invariant($"feed {inputs.FeedMbps:0.0} Mbps, {reason}"), device: false);
        return true;
    }

    /// <summary>Short tier name for the log: 1080P60, 1080P+, 4K, 720P …</summary>
    private static string QualityLabel(QualityCandidate candidate)
    {
        var name = candidate.Qn switch
        {
            Qn.P1080F60 => "1080P60",
            Qn.P720F60 => "720P60",
            Qn.P1080Plus => "1080P+",
            Qn.K4 => "4K",
            Qn.K8 => "8K",
            _ => PlayerQualityName(candidate.Qn, candidate.Qn.ToString(System.Globalization.CultureInfo.InvariantCulture)).Split(' ')[0],
        };
        return candidate.CodecId switch
        {
            VideoCodec.Hevc => name + "/hevc",
            VideoCodec.Av1 => name + "/av1",
            _ => name,
        };
    }

    #endregion

    #region Stream switch

    private const string SwitchingText = "正在为您切换至 ";
    private const string SwitchedText = "已为您切换至 ";
    private const string SwitchFailedText = "清晰度切换失败，已为您保持当前清晰度";

    /// <summary>A track that shows no picture this long after it was selected is given up for a reload.</summary>
    private static readonly TimeSpan SwitchCommitTimeout = TimeSpan.FromSeconds(20);

    /// <summary>The main player's picture counts as caught up within this much of its audio, at speed 1.</summary>
    private const double SwitchInStepSeconds = 0.12;

    /// <summary>From this long after the selection on, the new picture is also looked for by asking mpv.</summary>
    private static readonly TimeSpan SwitchPollAfter = TimeSpan.FromMilliseconds(1500);

    /// <summary>The main player shows frames of the new track this long before the cover comes off.</summary>
    private static readonly TimeSpan SwitchSettleTime = TimeSpan.FromMilliseconds(150);

    private static readonly TimeSpan InPlaceRetryPause = TimeSpan.FromSeconds(60);

    /// <summary>With less than this left to play (at speed 1) a switch goes without the bridge.</summary>
    private const double BridgeMinimumRemainingSeconds = 15;

    /// <summary>What can happen to playback while a switch is being prepared or cut over.</summary>
    private enum SwitchDisturbance
    {
        Pause,
        Seek,
        Buffering,
        Speed,
    }

    /// <summary>
    /// One change of video stream without a reload. It is prepared (the bridge is parked ahead of playback and
    /// released in step with it; the stream being played is not touched), then committed (the cover goes on and
    /// the main player selects the new track) and done when the main player shows frames again.
    /// </summary>
    private sealed class StreamSwitch
    {
        public required DashStream Target { get; init; }

        public required string Name { get; init; }

        /// <summary>The tier the automatic mode came from; null for a switch the user asked for.</summary>
        public QualityCandidate? AutoFrom { get; init; }

        public long StartedAt { get; } = Environment.TickCount64;

        public CancellationTokenSource Cancel { get; } = new();

        /// <summary>The main player was told to select the track.</summary>
        public bool Committed { get; set; }

        public long CommittedAt { get; set; }

        /// <summary>The bridge covers the main player.</summary>
        public bool Covered { get; set; }

        /// <summary>The main player reported that its picture stopped for the new track.</summary>
        public bool Restarting { get; set; }

        /// <summary>The new track shows frames; waiting for them to catch up with the audio.</summary>
        public bool CatchingUp { get; set; }

        public bool Finishing { get; set; }

        public bool Polling { get; set; }
    }

    /// <summary>
    /// Moves playback to the stream the quality setting now asks for (<see cref="PickVideo"/>): in place when the
    /// stream is a track of the file being played, by a reload at the current position otherwise.
    /// </summary>
    private void ChangeStream(bool auto, string? keepHost, QualityCandidate? autoFrom)
    {
        if (_playUrl is not { } playUrl || PickVideo(playUrl) is not { } target)
        {
            ReloadStreams(keepHost);
            return;
        }
        if (_switch is { } running)
        {
            if (SameStream(running.Target, target))
            {
                return;
            }
            if (running.Committed)
            {
                _switchQueued = true;
                return;
            }
            // The latest request wins.
            CancelSwitch(running);
        }

        var name = QualityName(playUrl, target.Id);
        _vm.ShowQualityNotice(new QualityNotice(SwitchingText, name, Lasting: true));
        if (!CanSwitchInPlace(target))
        {
            _noticeOnFirstFrame = name;
            _qualitySwitchPending = auto;
            ReloadStreams(keepHost);
            return;
        }

        var op = _switch = new StreamSwitch { Target = target, Name = name, AutoFrom = autoFrom };
        AppLog.Write("quality", $"switch in place to qn={target.Id} codec={target.CodecId} {target.Width}x{target.Height} ({(auto ? "auto" : "manual")})");
        if (!_vm.IsPlaying || _isSeeking || _bridge is null || _vm.Duration - _position < BridgeMinimumRemainingSeconds * _vm.Speed)
        {
            // A still picture needs no bridge: the new track simply takes its place. Nor is there room to park
            // one ahead of playback in the last seconds of a video.
            CommitSwitch(op);
            return;
        }
        _ = BridgeSwitchAsync(op);
    }

    private bool CanSwitchInPlace(DashStream target) =>
        _loaded && !_isLocal && _frameSinceRouteLoad && !_vm.IsBuffering && _variantUrls.ContainsKey(VariantKey(target)) &&
        Environment.TickCount64 >= _inPlaceBlockedUntil &&
        !(_playUrl?.ExpiresAt is { } expires && expires - DateTimeOffset.UtcNow < TimeSpan.FromMinutes(5));

    private static string QualityName(PlayUrlInfo playUrl, int qn) =>
        PlayerQualityName(qn, playUrl.AcceptQualities.FirstOrDefault(q => q.Quality == qn)?.Description ?? $"{qn}");

    /// <summary>Prepares the bridge while the current stream plays on, then cuts over under its cover.</summary>
    private async Task BridgeSwitchAsync(StreamSwitch op)
    {
        var inStep = false;
        try
        {
            var window = _surface!.PrepareCover();
            inStep = await _bridge!.StartAsync(window, _variantUrls[VariantKey(op.Target)], _vm.IsMirrored, op.Cancel.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            AppLog.Write("quality", $"bridge failed: {ex.Message}");
        }
        if (!ReferenceEquals(op, _switch) || op.Committed)
        {
            return;
        }
        if (!inStep)
        {
            FailSwitch(op);
            return;
        }
        _surface!.RaiseCover();
        op.Covered = true;
        CommitSwitch(op);
    }

    /// <summary>Selects the new track in the main player. Its audio plays on; its picture stops until the track is decoded.</summary>
    private void CommitSwitch(StreamSwitch op)
    {
        op.Committed = true;
        op.CommittedAt = Environment.TickCount64;
        if (_vm.IsPlaying && !_isSeeking && !_vm.IsBuffering)
        {
            _catchUpPosition = _position;
            _catchUpSpeed = _vm.Speed;
            Volatile.Write(ref _catchUpSince, Stopwatch.GetTimestamp());
        }
        var key = VariantKey(op.Target);
        _ = Task.Run(() =>
        {
            var selected = false;
            try
            {
                selected = _mpv.SelectVariant(key);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                AppLog.Write("quality", $"track selection failed: {ex.Message}");
            }
            if (!selected)
            {
                _dispatcher.TryEnqueue(() => FailSwitch(op));
            }
        });
    }

    private void OnVideoFlow(bool flowing)
    {
        if (_switch is not { Committed: true } op)
        {
            return;
        }
        if (!flowing)
        {
            op.Restarting = true;
        }
        else if (op.Restarting)
        {
            AwaitInStep(op);
        }
    }

    /// <summary>
    /// The new track shows its first frames. They may still be behind the audio (the decoder works through the
    /// stream from the key frame before the playback position); the switch is done once they have caught up.
    /// </summary>
    private void AwaitInStep(StreamSwitch op)
    {
        if (op.CatchingUp)
        {
            return;
        }
        op.CatchingUp = true;
        var tolerance = SwitchInStepSeconds * Math.Max(1, _vm.Speed);
        var token = op.Cancel.Token;
        _ = Task.Run(() =>
        {
            try
            {
                while (!_mpv.IsPictureInStep(tolerance))
                {
                    if (token.WaitHandle.WaitOne(30))
                    {
                        return;
                    }
                }
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            _dispatcher.TryEnqueue(() => FinishSwitch(op));
        });
    }

    /// <summary>
    /// Run with the health checks: gives up a committed switch that shows no picture, and looks for the new
    /// picture where mpv's report of it can be missing (a paused player shows a single frame).
    /// </summary>
    private void CheckSwitch(long now)
    {
        if (_switch is not { Committed: true, Finishing: false } op)
        {
            return;
        }
        var elapsed = now - op.CommittedAt;
        if (elapsed >= SwitchCommitTimeout.TotalMilliseconds)
        {
            FailSwitch(op);
            return;
        }
        if (elapsed < SwitchPollAfter.TotalMilliseconds || op.Polling || op.CatchingUp)
        {
            return;
        }
        op.Polling = true;
        var key = VariantKey(op.Target);
        _ = Task.Run(() =>
        {
            var shown = false;
            try
            {
                shown = _mpv.GetPropertyString("current-tracks/video/title") == key &&
                    (_mpv.GetPropertyDouble("estimated-vf-fps") is not null || _mpv.GetPropertyString("video-frame-info/picture-type") is not null);
            }
            catch (ObjectDisposedException)
            {
            }
            _dispatcher.TryEnqueue(() =>
            {
                op.Polling = false;
                if (shown && ReferenceEquals(op, _switch))
                {
                    AwaitInStep(op);
                }
            });
        });
    }

    private void FinishSwitch(StreamSwitch op)
    {
        if (op.Finishing || !ReferenceEquals(op, _switch))
        {
            return;
        }
        op.Finishing = true;
        if (!op.Covered)
        {
            CompleteSwitch(op);
            return;
        }
        // Both players show the same frames now; a few of the main player's go by before the cover comes off.
        var timer = _dispatcher.CreateTimer();
        timer.IsRepeating = false;
        timer.Interval = SwitchSettleTime;
        timer.Tick += (_, _) => CompleteSwitch(op);
        timer.Start();
    }

    private void CompleteSwitch(StreamSwitch op)
    {
        if (!ReferenceEquals(op, _switch))
        {
            return;
        }
        _switch = null;
        op.Cancel.Cancel();
        Uncover();
        _mpv.EndVariantCatchUp();
        _playingVideo = op.Target;
        _settledQualityQn = _vm.QualityQn;
        _settledCodecMode = _vm.CodecMode;

        // What was measured so far belongs to the stream left behind; the buffer of the new one starts empty.
        var now = Environment.TickCount64;
        _routeLoadedAt = now;
        _rebufferStartedAt = 0;
        Volatile.Write(ref _feedRate, -1);
        _samples.Clear();
        _rebuffers.Clear();
        _loadSerial++;
        _auto.OnLoad(now, sameHost: true);
        _auto.OnFirstFrame(now);
        UpdateFrameDropPolicy();

        AppLog.Write("quality", $"switched in place to qn={op.Target.Id} codec={op.Target.CodecId} after {now - op.StartedAt} ms");
        _vm.ShowQualityNotice(new QualityNotice(SwitchedText, op.Name));
        _ = RerouteAsync(op.Target);
        if (_switchQueued)
        {
            _switchQueued = false;
            SwitchStreams();
        }
    }

    /// <summary>
    /// Replaces the routing state, which is kept per video stream, with one for the stream now played, on the
    /// node in use: its fallbacks and stall recovery have to lead to this stream.
    /// </summary>
    private async Task RerouteAsync(DashStream video)
    {
        if (_playUrl is not { } playUrl || _route is not { } previous)
        {
            return;
        }
        var serial = _loadSerial;
        try
        {
            var route = await _cdn.PrepareAsync(video, PickAudio(playUrl), playUrl, CancellationToken.None, previous.Current.Host);
            if (serial != _loadSerial || !ReferenceEquals(_route, previous) || !ReferenceEquals(_playingVideo, video))
            {
                route.Dispose();
                return;
            }
            ReleaseRoute();
            _route = route;
            _routeVideo = video;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Write("cdn", $"prepare after a stream switch failed: {ex.Message}");
        }
    }

    /// <summary>
    /// The switch did not come about. One that was never committed left playback untouched, so the stream being
    /// played stays and the quality setting returns to it; one that was committed has no picture and is reloaded.
    /// </summary>
    private void FailSwitch(StreamSwitch op)
    {
        if (!ReferenceEquals(op, _switch))
        {
            return;
        }
        _switch = null;
        _switchQueued = false;
        op.Cancel.Cancel();
        Uncover();
        _inPlaceBlockedUntil = Environment.TickCount64 + (long)InPlaceRetryPause.TotalMilliseconds;
        AppLog.Write("quality", $"switch in place to qn={op.Target.Id} failed {(op.Committed ? "after the track was selected; reloading" : "while preparing; staying on the current stream")}");
        if (op.Committed)
        {
            _mpv.EndVariantCatchUp();
            _noticeOnFirstFrame = op.Name;
            _qualitySwitchPending = op.AutoFrom is not null;
            ReloadStreams(_route?.Current.Host);
            return;
        }

        if (op.AutoFrom is { } from)
        {
            if (_auto.Current is { } target)
            {
                _auto.OnSwitchFailed(target, from, Environment.TickCount64);
            }
            _vm.AutoQualityQn = _auto.Current?.Qn ?? 0;
        }
        else
        {
            _syncing = true;
            try
            {
                _vm.QualityQn = _settledQualityQn;
                _vm.CodecMode = _settledCodecMode;
            }
            finally
            {
                _syncing = false;
            }
            if (_playUrl is { } playUrl)
            {
                SyncAutoMode(playUrl);
            }
        }
        _vm.ShowQualityNotice(new QualityNotice(SwitchFailedText, null));
    }

    /// <summary>
    /// Playback was paused, sought, stalled or changed speed during a switch. The bridge only matches a picture
    /// that moves steadily, so it is taken away. A switch still being prepared is then committed at once, as the
    /// picture is interrupted anyway; only after a change of speed is it prepared again.
    /// </summary>
    private void DisturbSwitch(SwitchDisturbance disturbance)
    {
        if (_switch is not { } op)
        {
            return;
        }
        // From here on the position is mpv's again: playback no longer runs evenly from where it was.
        Volatile.Write(ref _catchUpSince, 0);
        if (op.Committed)
        {
            if (op.Covered)
            {
                op.Covered = false;
                Uncover();
            }
            return;
        }
        op.Cancel.Cancel();
        Uncover();
        if (disturbance != SwitchDisturbance.Speed || _bridge is null || !_vm.IsPlaying)
        {
            CommitSwitch(op);
            return;
        }
        var again = _switch = new StreamSwitch { Target = op.Target, Name = op.Name, AutoFrom = op.AutoFrom };
        _ = BridgeSwitchAsync(again);
    }

    /// <summary>Drops a switch that is still being prepared; the stream being played stays.</summary>
    private void CancelSwitch(StreamSwitch op)
    {
        if (ReferenceEquals(op, _switch))
        {
            _switch = null;
        }
        op.Cancel.Cancel();
        Uncover();
    }

    /// <summary>Ends whatever switch is under way because the file is being replaced. Returns it.</summary>
    private StreamSwitch? AbortSwitch()
    {
        _switchQueued = false;
        if (_switch is not { } op)
        {
            return null;
        }
        _switch = null;
        op.Cancel.Cancel();
        Uncover();
        if (op.Committed)
        {
            _mpv.EndVariantCatchUp();
        }
        return op;
    }

    /// <summary>Takes the bridge away; also ends the stand-in position of a switch, which every way out of one passes.</summary>
    private void Uncover()
    {
        Volatile.Write(ref _catchUpSince, 0);
        _playStateChangedAt = Stopwatch.GetTimestamp();
        _surface?.DropCover();
        _bridge?.Stop();
    }

    /// <summary>A reload that was to end in a new quality did not start: its notice goes.</summary>
    private void DropPendingNotice()
    {
        if (_noticeOnFirstFrame is not null)
        {
            _noticeOnFirstFrame = null;
            _vm.ShowQualityNotice(null);
        }
    }

    public void Dispose()
    {
        Tuning.PlaybackTuning.Changed -= OnTuningChanged;
        AbortSwitch();
        _bridge?.Dispose();
    }

    #endregion

    #region End and errors

    private void OnEndReached()
    {
        _vm.NotifyPlaybackEnded();
        if (_vm.LoopSingle)
        {
            _mpv.Seek(0);
            _mpv.Play();
            return;
        }
        if (_vm.AutoNext && _vm.Detail is { Parts.Count: > 1 } detail)
        {
            var index = detail.Parts.ToList().FindIndex(p => p.Cid == _vm.CurrentCid);
            if (index >= 0 && index + 1 < detail.Parts.Count)
            {
                _vm.Open(new PlayerLaunchRequest(detail.Bvid, detail.Parts[index + 1].Cid, detail.Title, detail.Cover) { KeepPart = true });
            }
        }
    }

    /// <summary>
    /// Stream errors are usually a dropped CDN node or an expired signed URL: try the next node first, then
    /// fetch a fresh play URL and resume where playback stopped, at most once per cooldown window.
    /// </summary>
    private void OnPlaybackError(string? error)
    {
        AppLog.Write("playback", $"stream error: {error}");
        if (_current is not { } current || !_loaded)
        {
            return;
        }
        if (_isLocal)
        {
            _loaded = false;
            _vm.IsBuffering = false;
            _vm.ShowToast(DamagedFileMessage);
            return;
        }
        if (ReloadExpiredPlayUrl("stream error"))
        {
            return;
        }
        // Before its first frame the route has not played anything: it goes on from where it was opened.
        var position = _frameSinceRouteLoad ? _position : _routeStart;
        if (_route?.NextHost() is { } next)
        {
            AppLog.Write("cdn", $"stream error, next node {next.Host}");
            PlayRoute(next, position, startPaused: !_vm.IsPlaying);
            return;
        }
        var now = Environment.TickCount64;
        if (now - _lastRecovery < ErrorRecoveryCooldown.TotalMilliseconds)
        {
            _vm.IsBuffering = false;
            _vm.ShowToast("播放出错，请稍后重试");
            return;
        }
        _lastRecovery = now;
        _ = StartAsync(current.Bvid, current.Cid, position, startPaused: !_vm.IsPlaying);
    }

    /// <summary>
    /// A stream of the node being played did not open (a node that refuses the URL answers 403 to every request).
    /// mpv does not end the file for it: it opens the rest, shows an empty first frame and reaches the end at once,
    /// which would read as the video having been watched to the end. The file is given up for the next node instead.
    /// </summary>
    private void OnStreamOpenFailed(string host)
    {
        if (!_loaded || _isLocal || _route?.Current.Host != host || Volatile.Read(ref _fileGeneration) <= _staleThroughGeneration)
        {
            return;
        }
        Volatile.Write(ref _staleThroughGeneration, Volatile.Read(ref _fileGeneration));
        _atEnd = false;
        OnPlaybackError($"{host} did not open the stream");
    }

    #endregion

    #region CDN health

    /// <summary>
    /// Runs every <see cref="HealthTick"/> while a stream is loaded: detects stalls (an empty buffer that does not
    /// refill, repeated short waits on an empty buffer, or a buffer draining faster than it fills) and starts
    /// background benchmarks once playback is healthy.
    /// </summary>
    private void CheckHealth()
    {
        if (!_loaded)
        {
            return;
        }
        var now = Environment.TickCount64;
        CheckSwitch(now);
        if (_route is not { } route || ReloadPending(now))
        {
            return;
        }
        if (_switch is not null)
        {
            // A remedy is already under way, and once the new track is selected the buffer is that of a stream
            // just opened at the playback position: nothing to judge the node by.
            return;
        }

        if (!_frameSinceRouteLoad)
        {
            var timeout = _routeIsQualitySwitch ? QualitySwitchStartupTimeout : StartupStallTimeout;
            if (_vm.IsPlaying && now - _routeLoadedAt >= timeout.TotalMilliseconds)
            {
                HandleStall(route, "no first frame", slowFeed: false);
            }
            return;
        }

        if (_bufferingSince > 0 && _vm.IsPlaying)
        {
            var afterSeek = now - _lastSeekAt < StallOptions.EmptyBufferConfirmAfterSeek.TotalMilliseconds;
            var confirm = afterSeek ? StallOptions.EmptyBufferConfirmAfterSeek : StallOptions.EmptyBufferConfirm;
            if (now - _bufferingSince >= confirm.TotalMilliseconds)
            {
                HandleStall(route, "empty buffer");
                return;
            }
        }

        if (CdnStallDetector.IsRebufferingRepeatedly(_rebuffers, TimeSpan.FromMilliseconds(now), StallOptions))
        {
            HandleStall(route, $"rebuffered {_rebuffers.Count} times");
            return;
        }

        if (now - _lastSampleAt >= StallOptions.SampleInterval.TotalMilliseconds)
        {
            _lastSampleAt = now;
            SamplePlayerStats();
            var ahead = Math.Max(0, _cacheEnd - _position);
            if (_vm.Duration > 0 && _cacheEnd >= _vm.Duration - 1)
            {
                // Cached to the end: the remaining buffer shrinks as playback approaches the end, which is not a stall.
                _samples.Clear();
            }
            else
            {
                _samples.Add(new PlaybackHealthSample(TimeSpan.FromMilliseconds(now), _position, ahead, _vm.IsPlaying, _isSeeking));
                if (_samples.Count > StallOptions.MaximumSamples)
                {
                    _samples.RemoveAt(0);
                }
                if (CdnStallDetector.ShouldPreemptivelyRecover(_samples, StallOptions))
                {
                    var trace = string.Join(' ', _samples.Select(s => FormattableString.Invariant($"{s.Position:0.0}/{s.BufferedAhead:0.0}")));
                    HandleStall(route, $"buffer draining (position/ahead {trace})");
                    return;
                }
            }
        }

        if (_cacheEnd - _position >= BenchmarkMinimumCacheSeconds)
        {
            if (_recoveryBenchmarkPending)
            {
                // After falling back to the issued URLs: re-measure while avoiding the stalled nodes. The winner
                // becomes the session's route for the next reload instead of interrupting healthy playback now.
                _recoveryBenchmarkPending = false;
                _ = RunBenchmarkAsync(route, recovery: true);
            }
            else if (!_refreshStarted && route.RefreshRecommended)
            {
                _refreshStarted = true;
                _ = RunBenchmarkAsync(route, recovery: false);
            }
        }
    }

    /// <summary>
    /// Tracks waits on an empty buffer in the middle of playback: each one is logged with its length and counted,
    /// so a host that keeps running dry in short waits is treated as stalled.
    /// </summary>
    private void OnBufferingChanged(bool buffering)
    {
        var now = Environment.TickCount64;
        if (buffering)
        {
            _bufferingSince = now;
            if (_loaded && _route is not null && _frameSinceRouteLoad && !_isSeeking && _vm.IsPlaying &&
                now - _lastSeekAt >= SeekRebufferGrace.TotalMilliseconds)
            {
                _rebufferStartedAt = now;
                _auto.OnRebuffer(now, began: true);
                _rebuffers.RemoveAll(t => now - t.TotalMilliseconds > StallOptions.RebufferWindow.TotalMilliseconds);
                _rebuffers.Add(TimeSpan.FromMilliseconds(now));
            }
            return;
        }
        _bufferingSince = 0;
        if (_rebufferStartedAt > 0)
        {
            AppLog.Write("playback", FormattableString.Invariant(
                $"rebuffered {now - _rebufferStartedAt} ms at {_position:0.0}s on {_route?.Current.Host}{FeedSuffix()}"));
            _rebufferStartedAt = 0;
            _auto.OnRebuffer(now, began: false);
        }
    }

    /// <summary>
    /// Shows the 「正在加载」 status while playback of a video that has shown its first frame stands still, with the
    /// download rate under it, and logs each wait with its cause and length.
    /// </summary>
    private void UpdateStall()
    {
        var now = Environment.TickCount64;
        var cause = _stall.Update(now, new PlaybackStallInput(
            FirstFrameShown: _vm.IsVideoReady,
            Paused: !_vm.IsPlaying,
            Ended: _atEnd,
            EmptyBuffer: _pausedForCache,
            Reloading: _loaded && !_frameSinceRouteLoad,
            Seeking: _isSeeking,
            CoreIdle: _coreIdle));
        if (cause == PlaybackStallCause.None)
        {
            if (_vm.IsStalled)
            {
                _vm.IsStalled = false;
                AppLog.Write("playback", FormattableString.Invariant(
                    $"loading status shown {now - _stallShownAt} ms ({_stallCause}) at {_position:0.0}s{FeedSuffix()}"));
            }
            return;
        }
        if (!_vm.IsStalled)
        {
            _stallCause = cause;
            _stallShownAt = now;
            _rateSampledAt = 0;
            _vm.DownloadRate = -1;
            _vm.IsStalled = true;
        }
        if (!_isLocal && now - _rateSampledAt >= StallRateInterval.TotalMilliseconds)
        {
            _rateSampledAt = now;
            var serial = _loadSerial;
            _ = Task.Run(() =>
            {
                try
                {
                    var rate = _mpv.GetPropertyDouble("cache-speed") ?? -1;
                    Volatile.Write(ref _feedRate, rate);
                    _dispatcher.TryEnqueue(() =>
                    {
                        if (serial == _loadSerial && _vm.IsStalled)
                        {
                            _vm.DownloadRate = rate;
                        }
                    });
                }
                catch (ObjectDisposedException)
                {
                }
            });
        }
    }

    /// <summary>The sampled download rate for a log line: it tells a slow host from a local hitch.</summary>
    private string FeedSuffix()
    {
        var feed = Volatile.Read(ref _feedRate);
        return feed < 0 ? string.Empty : FormattableString.Invariant($", feed {feed / 1024:0} KB/s");
    }

    /// <summary>
    /// Reads the download rate, the A/V offset and the frame drop counters off the UI thread (mpv may answer
    /// late while it is busy) and hands them to the automatic quality mode.
    /// </summary>
    private void SamplePlayerStats()
    {
        var serial = _loadSerial;
        _ = Task.Run(() =>
        {
            try
            {
                var feed = _mpv.GetPropertyDouble("cache-speed") ?? -1;
                Volatile.Write(ref _feedRate, feed);
                var dropped = (_mpv.GetPropertyDouble("frame-drop-count") ?? 0) + (_mpv.GetPropertyDouble("decoder-frame-drop-count") ?? 0) +
                    (_mpv.GetPropertyDouble("vo-delayed-frame-count") ?? 0);
                var stats = new PlayerStats(
                    feed, _mpv.GetPropertyDouble("avsync") ?? 0, (long)dropped, _mpv.GetPropertyString("demuxer-cache-idle") == "yes");                _dispatcher.TryEnqueue(() =>
                {
                    if (serial == _loadSerial)
                    {
                        OnPlayerStats(stats);
                    }
                });
            }
            catch (ObjectDisposedException)
            {
            }
        });
    }

    /// <summary>
    /// Past the deadline of the signed URLs every host rejects new requests, so a stall or error then needs a fresh
    /// play URL rather than another host. Returns true when the reload is under way.
    /// </summary>
    private bool ReloadExpiredPlayUrl(string reason)
    {
        if (_current is not { } current || _playUrl?.ExpiresAt is not { } expires ||
            expires - DateTimeOffset.UtcNow > PlayUrlExpiryMargin)
        {
            return false;
        }
        var now = Environment.TickCount64;
        if (now - _lastRecovery >= ErrorRecoveryCooldown.TotalMilliseconds)
        {
            _lastRecovery = now;
            AppLog.Write("playback", FormattableString.Invariant($"{reason} after the play URL expired, reloading at {_position:0.0}s"));
            _ = StartAsync(current.Bvid, current.Cid, _position, startPaused: !_vm.IsPlaying);
        }
        return true;
    }

    /// <param name="slowFeed">The stall is one a lighter stream could cure, unlike a stream that never started.</param>
    private void HandleStall(CdnPlaybackSession route, string reason, bool slowFeed = true)
    {
        if (ReloadExpiredPlayUrl(reason))
        {
            _bufferingSince = _bufferingSince > 0 ? Environment.TickCount64 : 0;
            _samples.Clear();
            _rebuffers.Clear();
            return;
        }
        if (slowFeed && (TryStepDownSuperResolution(reason) || TryStepDownOnStall(route, reason)))
        {
            return;
        }
        var decision = route.ReportStall();
        if (decision.Action is CdnStallAction.NoAlternative or CdnStallAction.Inactive && !_auto.NodeLeverSpent)
        {
            // No node left to try: from here on quality may step down as far as the feed demands.
            _auto.NodeLeverSpent = true;
            if (slowFeed && TryStepDownOnStall(route, reason))
            {
                return;
            }
        }
        if (decision.RetryBenchmark)
        {
            _recoveryBenchmarkPending = true;
        }
        if (decision.Switched && decision.Route is { } next)
        {
            AppLog.Write("cdn", $"{reason} on {decision.FromHost}, switching to {next.Host} at {_position:0.0}s{FeedSuffix()}");
            PlayRoute(next, _position, startPaused: !_vm.IsPlaying);
        }
        else
        {
            // Cooldown or no alternative: wait for the next confirmation before asking again.
            _bufferingSince = _bufferingSince > 0 ? Environment.TickCount64 : 0;
            _samples.Clear();
            _rebuffers.Clear();
        }
    }

    private static async Task RunBenchmarkAsync(CdnPlaybackSession route, bool recovery)
    {
        try
        {
            var outcome = await route.RefreshAsync(recovery);
            AppLog.Write("cdn", $"benchmark ({(recovery ? "recovery" : "refresh")}) best {outcome.Recommended.Host}, changed={outcome.Changed}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Write("cdn", $"benchmark failed: {ex.Message}");
        }
    }

    #endregion
}
