using System.Globalization;
using BiliNative.App.Services;
using BiliNative.Player;

namespace BiliNative.App.Player.Tuning;

/// <summary>Why frame interpolation stepped back.</summary>
internal enum FrameInterpolationFailure
{
    /// <summary>The filter could not run.</summary>
    Unavailable,

    /// <summary>Playback fell behind with it.</summary>
    Overloaded,
}

/// <summary>
/// Runs frame interpolation in one player while it is asked for and the window is shown: the player renders with
/// Vulkan on the adapter that has the optical flow engine, decodes there too, and mpv's <c>fruc_vulkan</c> filter
/// raises the frame rate to the <see cref="Choice"/>. Otherwise it renders with D3D11, the way it is created.
/// <para>
/// The video decides whether it is interpolated: not one of 4K or HDR, nor one whose frame rate is already near
/// the choice. <see cref="SourceChanged"/> says what it is. Changes are followed on a worker thread: changing the
/// renderer holds the picture for a few seconds while the adapter wakes, going back for under one.
/// </para>
/// <para>
/// The engine works at the best of its <see cref="Levels"/> that the video leaves it time for. Playback that
/// falls behind with the filter goes down a level, and from the lowest is reported through <see cref="Failed"/>,
/// once until the choice changes: the window steps the choice down.
/// </para>
/// </summary>
internal sealed class FrameInterpolation : IDisposable
{
    private const string FilterLabel = "fruc";

    /// <summary>A video is interpolated only when the choice raises its frame rate by at least this factor.</summary>
    public const double MinimumGain = 1.1;

    /// <summary>Pictures whose shorter side is beyond this (4K) are not interpolated.</summary>
    private const int MaximumShortSide = 1440 + 8;

    /// <summary>
    /// How carefully the engine looks for motion, best first, each with the most pixels a second of video it keeps
    /// up with on the slowest adapter that has the engine (measured on an RTX 3050 Laptop, at a bit over half of the
    /// engine's time): up to 1080p at 30 fps, up to 1080p at 60 fps, anything. The level decides how well what
    /// stands still in a moving picture is left alone, burnt-in subtitles above all: against the lowest, the
    /// highest halves to quarters how far they are pulled about. A finer grid than 4×4 costs more and gains nothing.
    /// </summary>
    private static readonly (string Name, double PixelRate)[] Levels =
    [
        ("slow", 65e6),
        ("medium", 135e6),
        ("fast", double.PositiveInfinity),
    ];

    /// <summary>Playback is behind when it advances less than this share of the time that passes.</summary>
    private const double BehindProgress = 0.85;

    /// <summary>Playback is behind when the picture is this many seconds later than the sound.</summary>
    private const double BehindAudio = 0.2;

    /// <summary>This many checks in a row behind, and the adapter does not keep up.</summary>
    private const int BehindLimit = 3;

    private static readonly TimeSpan PromptTime = TimeSpan.FromMilliseconds(40);

    /// <summary>A video whose frame rate cannot be read yet is looked at again after this long.</summary>
    private static readonly TimeSpan SourceRetryTime = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan CheckGrace = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan FirstFrameTime = TimeSpan.FromMilliseconds(600);

    private readonly MpvPlayer _player;
    private readonly Timer _timer;
    private readonly Timer _checkTimer;
    private readonly Lock _gate = new();

    private volatile int _choice;
    private volatile bool _onScreen;

    /// <summary>The filter failed; frame interpolation stays off until the choice changes.</summary>
    private volatile bool _failed;

    /// <summary>A new file started and what is known of the previous video no longer holds.</summary>
    private volatile bool _newFile = true;

    // Under _gate.
    private bool _vulkan;
    private bool _adapterSet;
    private int _filterFps;
    private int _filterLevel;

    /// <summary>The best of the <see cref="Levels"/> playback has not fallen behind with, while the choice stays on.</summary>
    private int _bestLevel;
    private (double Fps, long Pixels, bool Eligible)? _source;
    private bool _disposed;
    private bool _checking;
    private bool _overloaded;
    private long _judgedFrom;
    private long _checkedAt;
    private double _checkedPosition;
    private double _checkedLate;
    private int _behind;

    /// <param name="player">A player created with D3D11. Called on the UI thread.</param>
    public FrameInterpolation(MpvPlayer player)
    {
        _player = player;
        _timer = new Timer(_ => Update());
        _checkTimer = new Timer(_ => Check());
        player.VideoReconfigured += Schedule;
        player.FileStarted += OnFileStarted;
        player.LogMessage += OnLog;
        PlaybackTuning.Changed += Schedule;
        if (PlaybackTuning.Settings.FrameInterpolation)
        {
            PlaybackTuning.FindFrameInterpolationAdapter();
        }
    }

    /// <summary>Raised on a worker thread around a change of renderer: true before it, false once the picture moves again.</summary>
    public event Action<bool>? Switching;

    /// <summary>Raised on a worker thread when frame interpolation did not work.</summary>
    public event Action<FrameInterpolationFailure>? Failed;

    /// <summary>
    /// Raised on a worker thread when what is known of the video changes: its frame rate, 0 while there is none,
    /// and whether it may be interpolated at all.
    /// </summary>
    public event Action<double, bool>? SourceChanged;

    /// <summary>The frame rate chosen with the 插帧 button, 0 for none. Set on the UI thread.</summary>
    public int Choice
    {
        get => _choice;
        set
        {
            if (_choice != value)
            {
                _choice = value;
                _failed = false;
                lock (_gate)
                {
                    _overloaded = false;
                    if (value == 0)
                    {
                        // Turned on again, the adapter is given the chance of the best level again.
                        _bestLevel = 0;
                    }
                }
                Schedule();
            }
        }
    }

    /// <summary>
    /// Whether the window of the player is shown. A hidden one goes back to D3D11, which lets the adapter sleep.
    /// Set on the UI thread.
    /// </summary>
    public bool IsOnScreen
    {
        get => _onScreen;
        set
        {
            if (_onScreen != value)
            {
                _onScreen = value;
                Schedule();
            }
        }
    }

    public void Dispose()
    {
        PlaybackTuning.Changed -= Schedule;
        _player.VideoReconfigured -= Schedule;
        _player.FileStarted -= OnFileStarted;
        _player.LogMessage -= OnLog;
        lock (_gate)
        {
            _disposed = true;
        }
        _timer.Dispose();
        _checkTimer.Dispose();
    }

    private void OnFileStarted()
    {
        _newFile = true;
        Schedule();
    }

    /// <summary>Called on mpv's event thread.</summary>
    private void OnLog(string prefix, string text)
    {
        if (prefix == "vf" && text.Contains($"filter {FilterLabel} ", StringComparison.Ordinal) && !_failed)
        {
            _failed = true;
            AppLog.Write("playback", $"frame interpolation failed: {text}");
            Schedule();
            Failed?.Invoke(FrameInterpolationFailure.Unavailable);
        }
    }

    private void Schedule() => Schedule(PromptTime);

    private void Schedule(TimeSpan delay)
    {
        try
        {
            _timer.Change(delay, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void Update()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            try
            {
                Apply();
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException ex)
            {
                AppLog.Write("playback", $"frame interpolation update failed: {ex.Message}");
            }
        }
    }

    private void Apply()
    {
        // The picture's parameters are gone for a moment while the renderer or the stream changes: the video
        // stays what it was until another file starts, and one not known yet is looked at again shortly.
        var read = ReadSource();
        var source = read ?? (_newFile ? null : _source);
        if (read is not null)
        {
            _newFile = false;
        }
        else if (_player.GetPropertyString("idle-active") != "yes" && source is null)
        {
            Schedule(SourceRetryTime);
        }
        if (source != _source)
        {
            _source = source;
            if (source is { } video)
            {
                AppLog.Write("playback", FormattableString.Invariant(
                    $"frame interpolation source {video.Fps:0.###} fps{(video.Eligible ? string.Empty : ", 4K or HDR")}"));
            }
            SourceChanged?.Invoke(source?.Fps ?? 0, source?.Eligible ?? true);
        }

        var choice = _choice;
        var asked = !_failed && _onScreen && choice > 0 && PlaybackTuning.IsFrameInterpolationOffered && !PlaybackTuning.IsSavingPower;
        // Before the video is known the renderer changes already, while it loads.
        var fits = source is not { } known || (known.Eligible && choice >= known.Fps * MinimumGain);
        var vulkan = asked && fits;
        var filterFps = vulkan && source is not null ? choice : 0;
        var level = filterFps != 0 && source is { } shown
            ? Math.Max(_bestLevel, Array.FindIndex(Levels, l => shown.Fps * shown.Pixels <= l.PixelRate))
            : _filterLevel;
        var idle = _player.GetPropertyString("idle-active") == "yes";

        if ((filterFps != _filterFps || level != _filterLevel) && _filterFps != 0)
        {
            _player.Command("vf", "remove", "@" + FilterLabel);
            _filterFps = 0;
        }
        if (vulkan != _vulkan || (!_adapterSet && idle && PlaybackTuning.FrameInterpolationAdapter is not null))
        {
            ChangeRenderer(vulkan, idle);
        }
        if (filterFps != _filterFps)
        {
            _player.Command("vf", "add", string.Create(
                CultureInfo.InvariantCulture, $"@{FilterLabel}:fruc_vulkan=fps={filterFps}:perf={Levels[level].Name}:grid=4"));
            _filterFps = filterFps;
            _filterLevel = level;
            AppLog.Write("playback", FormattableString.Invariant(
                $"frame interpolation to {filterFps} fps from {source?.Fps:0.###} fps, {Levels[level].Name} optical flow"));
        }
        else if (vulkan && _player.GetPropertyString("hwdec") != "vulkan")
        {
            // The decoding setting changed meanwhile, and with it what the player decodes with.
            _player.SetProperty("hwdec", "vulkan");
        }
        Watch();
    }

    /// <summary>
    /// Moves the player to Vulkan or back to D3D11; the renderer is replaced before each call returns, and a picture
    /// that is playing stands still meanwhile. The adapter is named while the player shows nothing, since naming it
    /// also replaces the renderer: otherwise it is named on the way to Vulkan.
    /// </summary>
    private void ChangeRenderer(bool vulkan, bool idle)
    {
        var announced = vulkan != _vulkan && !idle && _player.GetPropertyDouble("video-params/w") is > 0;
        if (announced)
        {
            Switching?.Invoke(true);
        }
        try
        {
            lock (PlaybackTuning.RendererChange)
            {
                if (!_adapterSet && PlaybackTuning.FrameInterpolationAdapter is { } adapter && (vulkan || idle))
                {
                    _player.SetProperty("vulkan-device", adapter);
                    _adapterSet = true;
                }
                if (vulkan == _vulkan)
                {
                    return;
                }
                if (vulkan)
                {
                    // The D3D11 renderer of super resolution is left behind on its adapter; it goes back to the default one.
                    if (!string.IsNullOrEmpty(_player.GetPropertyString("d3d11-adapter")))
                    {
                        _player.SetProperty("d3d11-adapter", string.Empty);
                    }
                    _player.SetProperty("hwdec", "vulkan");
                    _player.SetProperty("gpu-api", "vulkan");
                }
                else
                {
                    _player.SetProperty("hwdec", PlaybackTuning.DecoderHwdec);
                    _player.SetProperty("gpu-api", "d3d11");
                }
                _vulkan = vulkan;
                AppLog.Write("playback", vulkan ? "frame interpolation on, rendering with Vulkan" : "frame interpolation off, rendering with D3D11");
            }
        }
        finally
        {
            if (announced)
            {
                if (_vulkan == vulkan)
                {
                    Thread.Sleep(FirstFrameTime);
                }
                Switching?.Invoke(false);
            }
        }
    }

    /// <summary>The frame rate of the video and whether it may be interpolated; null while there is none.</summary>
    private (double Fps, long Pixels, bool Eligible)? ReadSource()
    {
        var width = _player.GetPropertyDouble("video-params/w") ?? 0;
        var height = _player.GetPropertyDouble("video-params/h") ?? 0;
        if (width < 1 || height < 1 || _player.GetPropertyString("current-tracks/video/image") == "yes")
        {
            return null;
        }
        var fps = _player.GetPropertyDouble("container-fps") is > 0 and var container ? container
            : _filterFps == 0 && _player.GetPropertyDouble("estimated-vf-fps") is > 0 and var estimated ? estimated
            : 0;
        if (fps <= 0)
        {
            return null;
        }
        var hdr = _player.GetPropertyString("video-params/gamma") is "pq" or "hlg";
        var eligible = !hdr && Math.Min(width, height) <= MaximumShortSide;
        return (Math.Round(fps, 3), (long)width * (long)height, eligible);
    }

    /// <summary>Has playback checked while the filter is in the chain, from a fresh start.</summary>
    private void Watch()
    {
        _judgedFrom = Environment.TickCount64 + (long)CheckGrace.TotalMilliseconds;
        _checkedAt = 0;
        _behind = 0;
        var checking = _filterFps > 0 && !_overloaded;
        if (checking != _checking)
        {
            _checking = checking;
            var period = checking ? CheckInterval : Timeout.InfiniteTimeSpan;
            _checkTimer.Change(period, period);
        }
    }

    /// <summary>
    /// Takes playback that has been behind for <see cref="BehindLimit"/> checks in a row down a level, and reports
    /// it from the lowest: the position advanced less than the time that passed, or the picture is late against the
    /// sound and not gaining on it. Pauses, seeks and waits for data are not playback to judge.
    /// </summary>
    private void Check()
    {
        lock (_gate)
        {
            if (_disposed || !_checking)
            {
                return;
            }
            try
            {
                var now = Environment.TickCount64;
                if (now < _judgedFrom || _player.GetPropertyDouble("time-pos") is not { } position ||
                    _player.GetPropertyString("core-idle") != "no")
                {
                    _checkedAt = 0;
                    _behind = 0;
                    return;
                }
                var late = _player.GetPropertyDouble("avsync") ?? 0;
                var (previousAt, previous, previousLate) = (_checkedAt, _checkedPosition, _checkedLate);
                (_checkedAt, _checkedPosition, _checkedLate) = (now, position, late);
                if (previousAt == 0)
                {
                    return;
                }
                var expected = (now - previousAt) / 1000.0 * (_player.GetPropertyDouble("speed") ?? 1);
                var advanced = position - previous;
                if (advanced < 0 || advanced > expected * 1.5 + 0.1)
                {
                    _behind = 0;
                    return;
                }
                _behind = advanced < expected * BehindProgress || (late >= BehindAudio && late >= previousLate) ? _behind + 1 : 0;
                if (_behind < BehindLimit)
                {
                    return;
                }
                AppLog.Write("playback", FormattableString.Invariant(
                    $"frame interpolation to {_filterFps} fps with {Levels[_filterLevel].Name} optical flow does not keep up: {advanced:0.00}s played in {expected:0.00}s, picture {late:0.00}s late"));
                if (_filterLevel < Levels.Length - 1)
                {
                    _bestLevel = _filterLevel + 1;
                    Apply();
                    return;
                }
                _overloaded = true;
                Watch();
                Failed?.Invoke(FrameInterpolationFailure.Overloaded);
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException ex)
            {
                AppLog.Write("playback", $"frame interpolation check failed: {ex.Message}");
            }
        }
    }
}
