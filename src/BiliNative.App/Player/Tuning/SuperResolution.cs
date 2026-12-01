using System.Globalization;
using BiliNative.App.Services;
using BiliNative.Player;

namespace BiliNative.App.Player.Tuning;

/// <summary>Why super resolution turned itself off.</summary>
internal enum SuperResolutionFailure
{
    /// <summary>The driver did not turn it on.</summary>
    Unavailable,

    /// <summary>Playback fell behind with it.</summary>
    Overloaded,
}

/// <summary>
/// Runs super resolution in one player while it is asked for and the picture is on screen: the player renders on
/// the adapter that provides it, and a filter in its video chain enlarges each frame towards the
/// <see cref="Target"/>. By default it enlarges by no more than the picture is shown larger than it is, and the
/// renderer's own scaler does what is left; with <see cref="PlaybackSettings.SuperResolutionFullScreenOnly"/> off it
/// enlarges to the target whatever the window, and the renderer fits the result to it.
/// <para>
/// Whatever changes the factor (another video or stream, the window's size, the target, the settings, the power
/// source) is followed after it has settled, on a worker thread: the state of the player is read from its playback
/// loop, and changing the adapter holds the picture for a second or two.
/// </para>
/// <para>
/// An adapter that is held back, as most are on battery, may not keep up: playback that falls behind with the
/// filter in the chain goes back to the default adapter, and <see cref="Failed"/> says so.
/// </para>
/// </summary>
internal sealed class SuperResolution : IDisposable
{
    private const string FilterLabel = "superres";

    /// <summary>
    /// The filter in the chain is kept while the factor is within this share of its own: replacing it holds the
    /// picture for a moment.
    /// </summary>
    private const double ScaleTolerance = 0.01;

    /// <summary>Playback is behind when it advances less than this share of the time that passes.</summary>
    private const double BehindProgress = 0.85;

    /// <summary>Playback is behind when the picture is this many seconds later than the sound.</summary>
    private const double BehindAudio = 0.2;

    /// <summary>This many checks in a row behind, and the adapter does not keep up.</summary>
    private const int BehindLimit = 3;

    /// <summary>A window that is being resized is followed once it has kept a size this long.</summary>
    private static readonly TimeSpan SettleTime = TimeSpan.FromMilliseconds(300);

    /// <summary>A new picture is followed at once, but for the events that come with it in a burst.</summary>
    private static readonly TimeSpan PromptTime = TimeSpan.FromMilliseconds(40);

    /// <summary>How often playback is checked for keeping up while the filter is in the chain.</summary>
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(1);

    /// <summary>Playback is not judged this long after a change: a new renderer or filter takes a moment to get going.</summary>
    private static readonly TimeSpan CheckGrace = TimeSpan.FromSeconds(3);

    /// <summary>The first frames of a new renderer come this long after it is there.</summary>
    private static readonly TimeSpan FirstFrameTime = TimeSpan.FromMilliseconds(600);

    private readonly MpvPlayer _player;
    private readonly Timer _timer;
    private readonly Timer _checkTimer;
    private readonly Lock _timerGate = new();
    private readonly Lock _gate = new();
    private long _promptDue;

    // UI thread.
    private bool _onScreen;

    private volatile int _target;
    private volatile int _displayLimit = int.MaxValue;

    /// <summary>The adapter to render on, null for the default one without super resolution.</summary>
    private volatile string? _wantedAdapter;

    /// <summary>Super resolution has failed; it stays off until it is asked for anew.</summary>
    private volatile bool _failed;

    /// <summary>The filter in the chain has failed since the last update.</summary>
    private volatile bool _filterFailed;

    // Under _gate.
    private string? _adapter;
    private double _scale;
    private (int Width, int Height) _source;
    private (int Width, int Height) _rejected;
    private bool _disposed;
    private bool _checking;
    private long _judgedFrom;
    private long _checkedAt;
    private double _checkedPosition;
    private double _checkedLate;
    private int _behind;

    /// <param name="player">A player created on the default adapter. Called on the UI thread.</param>
    public SuperResolution(MpvPlayer player)
    {
        _player = player;
        _timer = new Timer(_ => Update());
        _checkTimer = new Timer(_ => Check());
        player.VideoReconfigured += OnPictureChanged;
        player.WindowResized += OnWindowResized;
        player.LogMessage += OnLog;
        PlaybackTuning.Changed += OnTuningChanged;
    }

    /// <summary>
    /// Raised on a worker thread around a change of adapter, which holds the picture: true before it, false once
    /// the picture moves again.
    /// </summary>
    public event Action<bool>? Switching;

    /// <summary>Raised on a worker thread when super resolution has turned itself off.</summary>
    public event Action<SuperResolutionFailure>? Failed;

    /// <summary>
    /// The height to enlarge the picture to, <see cref="SuperResolutionLadder.NextTier"/> for the tier above the
    /// picture's own, 0 for no super resolution. Set on the UI thread.
    /// </summary>
    public int Target
    {
        get => _target;
        set
        {
            if (_target != value)
            {
                _target = value;
                _failed = false;
                Follow();
                Schedule(PromptTime);
            }
        }
    }

    /// <summary>The shorter side of the display the picture is on, in pixels: no tier above it is used. Set on the UI thread.</summary>
    public int DisplayLimit
    {
        get => _displayLimit;
        set
        {
            if (_displayLimit != value)
            {
                _displayLimit = value;
                Schedule(PromptTime);
            }
        }
    }

    /// <summary>
    /// Whether the picture of the player is on screen. Super resolution runs, and its adapter is in use, only
    /// while it is: a player whose window is hidden or covered leaves the adapter to others, or to go to sleep.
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
                Follow();
            }
        }
    }

    public void Dispose()
    {
        PlaybackTuning.Changed -= OnTuningChanged;
        _player.VideoReconfigured -= OnPictureChanged;
        _player.WindowResized -= OnWindowResized;
        _player.LogMessage -= OnLog;
        lock (_gate)
        {
            _disposed = true;
        }
        _timer.Dispose();
        _checkTimer.Dispose();
    }

    /// <summary>Takes up what the target, the settings and the power source ask for now. UI thread.</summary>
    private void Follow()
    {
        var adapter = _onScreen && _target != 0 ? PlaybackTuning.SuperResolutionAdapter : null;
        if (adapter != _wantedAdapter)
        {
            _wantedAdapter = adapter;
            Schedule(PromptTime);
        }
    }

    /// <summary>The settings may also change how far the picture is enlarged.</summary>
    private void OnTuningChanged()
    {
        Follow();
        Schedule(PromptTime);
    }

    private void OnPictureChanged() => Schedule(PromptTime);

    private void OnWindowResized() => Schedule(SettleTime);

    /// <summary>Called on mpv's event thread.</summary>
    private void OnLog(string prefix, string text)
    {
        if (prefix == "d3d11vpp" && text.StartsWith("Failed to enable", StringComparison.Ordinal))
        {
            if (!_failed)
            {
                _failed = true;
                AppLog.Write("playback", $"super resolution is not available: {text}");
                Schedule(PromptTime);
                Failed?.Invoke(SuperResolutionFailure.Unavailable);
            }
        }
        else if (prefix == "vf" && text.Contains($"filter {FilterLabel} ", StringComparison.Ordinal))
        {
            _filterFailed = true;
            Schedule(PromptTime);
        }
    }

    /// <summary>An update after <paramref name="delay"/>; a later request replaces it, but none puts off a prompt one.</summary>
    private void Schedule(TimeSpan delay)
    {
        lock (_timerGate)
        {
            var now = Environment.TickCount64;
            if (delay <= PromptTime)
            {
                _promptDue = now + (long)delay.TotalMilliseconds;
            }
            else if (_promptDue >= now)
            {
                return;
            }
            try
            {
                _timer.Change(delay, Timeout.InfiniteTimeSpan);
            }
            catch (ObjectDisposedException)
            {
            }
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
                Watch();
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException ex)
            {
                AppLog.Write("playback", $"super resolution update failed: {ex.Message}");
            }
        }
    }

    private void Apply()
    {
        var adapter = _failed ? null : _wantedAdapter;
        if (adapter != _adapter)
        {
            if (adapter is null)
            {
                // The filter belongs to the adapter that is left: it goes first.
                RemoveFilter();
            }
            // The renderer is replaced before the call returns; a picture that is playing stands still meanwhile.
            var playing = Measure() is not null;
            if (playing)
            {
                Switching?.Invoke(true);
            }
            try
            {
                lock (PlaybackTuning.RendererChange)
                {
                    // Setting the adapter replaces the renderer even when it stays the same; frame interpolation
                    // may already have gone back to the default one.
                    if (_player.GetPropertyString("d3d11-adapter") != (adapter ?? string.Empty))
                    {
                        _player.SetProperty("d3d11-adapter", adapter ?? string.Empty);
                    }
                }
            }
            finally
            {
                if (playing)
                {
                    Thread.Sleep(FirstFrameTime);
                    Switching?.Invoke(false);
                }
            }
            _adapter = adapter;
            _rejected = default;
            AppLog.Write("playback", adapter is null ? "super resolution off, rendering on the default adapter" : $"super resolution on, rendering on {adapter}");
        }
        if (adapter is null)
        {
            return;
        }

        if (_filterFailed)
        {
            _filterFailed = false;
            if (_scale > 0)
            {
                // Not tried again for a picture of this size.
                _rejected = _source;
                AppLog.Write("playback", FormattableString.Invariant($"super resolution failed for {_source.Width}x{_source.Height} at x{_scale:0.###}"));
            }
        }
        if (Measure() is not { } picture)
        {
            // Nothing is shown; what is in the chain suits the next picture as well as anything.
            return;
        }
        var scale = SuperResolutionLadder.Scale(_target, picture.Width, picture.Height, _displayLimit);
        if (PlaybackTuning.Settings.SuperResolutionFullScreenOnly)
        {
            scale = Math.Min(scale, Math.Max(picture.ShownWidth / picture.Width, picture.ShownHeight / picture.Height));
        }
        var source = (picture.Width, picture.Height);
        if (scale < SuperResolutionLadder.MinimumScale || source == _rejected)
        {
            RemoveFilter();
            return;
        }
        if (_scale > 0 && source == _source && Math.Abs(scale - _scale) <= _scale * ScaleTolerance)
        {
            return;
        }
        // A filter of this name already in the chain is replaced where it is.
        _player.CommandAsync("vf", "add", string.Create(
            CultureInfo.InvariantCulture, $"@{FilterLabel}:d3d11vpp=scale={scale:0.#####}:scaling-mode=nvidia"));
        _scale = scale;
        _source = source;
        AppLog.Write("playback", FormattableString.Invariant(
            $"super resolution x{scale:0.###}: {source.Width}x{source.Height} shown at {picture.ShownWidth:0}x{picture.ShownHeight:0}"));
    }

    private void RemoveFilter()
    {
        if (_scale > 0)
        {
            _player.CommandAsync("vf", "remove", "@" + FilterLabel);
            _scale = 0;
            _source = default;
        }
    }

    /// <summary>
    /// The size of the picture as it is decoded and, in pixels of the display, as it is shown; null while there
    /// is none.
    /// </summary>
    private (int Width, int Height, double ShownWidth, double ShownHeight)? Measure()
    {
        double Read(string name) => _player.GetPropertyDouble(name) ?? double.NaN;

        var width = Read("video-params/w");
        var height = Read("video-params/h");
        var shownWidth = Read("osd-dimensions/w") - Read("osd-dimensions/ml") - Read("osd-dimensions/mr");
        var shownHeight = Read("osd-dimensions/h") - Read("osd-dimensions/mt") - Read("osd-dimensions/mb");
        if (!(width >= 1 && height >= 1 && shownWidth >= 1 && shownHeight >= 1))
        {
            return null;
        }
        // A picture that is shown turned has its sides the other way round on the display.
        if (_player.GetPropertyDouble("video-params/rotate") is { } rotate && (int)rotate % 180 == 90)
        {
            (shownWidth, shownHeight) = (shownHeight, shownWidth);
        }
        return ((int)width, (int)height, shownWidth, shownHeight);
    }

    /// <summary>
    /// Has playback checked while the filter is in the chain, from a fresh start: whatever led here may have held
    /// it up.
    /// </summary>
    private void Watch()
    {
        _judgedFrom = Environment.TickCount64 + (long)CheckGrace.TotalMilliseconds;
        _checkedAt = 0;
        _behind = 0;
        var checking = _scale > 0;
        if (checking != _checking)
        {
            _checking = checking;
            var period = checking ? CheckInterval : Timeout.InfiniteTimeSpan;
            _checkTimer.Change(period, period);
        }
    }

    /// <summary>
    /// Gives the adapter up when playback has been behind for <see cref="BehindLimit"/> checks in a row: the
    /// position advanced less than the time that passed, or the picture is late against the sound and not gaining
    /// on it. Pauses, seeks and waits for data are not playback to judge.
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
                    // A seek.
                    _behind = 0;
                    return;
                }
                // A late picture that gains on the sound is catching up after a halt.
                _behind = advanced < expected * BehindProgress || (late >= BehindAudio && late >= previousLate) ? _behind + 1 : 0;
                if (_behind < BehindLimit)
                {
                    return;
                }
                _failed = true;
                AppLog.Write("playback", FormattableString.Invariant(
                    $"super resolution given up, {_adapter} does not keep up: {advanced:0.00}s played in {expected:0.00}s, picture {late:0.00}s late"));
                Apply();
                Watch();
                Failed?.Invoke(SuperResolutionFailure.Overloaded);
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException ex)
            {
                AppLog.Write("playback", $"super resolution check failed: {ex.Message}");
            }
        }
    }
}
