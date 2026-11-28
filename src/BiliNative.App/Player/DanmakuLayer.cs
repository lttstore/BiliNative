using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace BiliNative.App.Player;

/// <summary>
/// Shows danmaku as composition visuals over the video. Every danmaku is one sprite whose text has been drawn
/// once; where it is, and whether it shows, is an expression of a single animated playback clock, evaluated by
/// the compositor on every display frame. Motion therefore runs at the refresh rate of the display whatever the
/// frame rate of the video, and does not depend on the UI thread, which only starts, stops and steers the clock
/// and brings sprites in ahead of their time.
/// </summary>
internal sealed class DanmakuLayer
{
    /// <summary>
    /// Sprites compare the playback time with their start time modulo this many seconds, so that the clock can
    /// stay small: single-precision time is then exact to a few hundredths of a millisecond however long the
    /// video is. A sprite must not live longer than the period.
    /// </summary>
    private const double Period = 128;

    /// <summary>How far ahead of the playhead danmaku are drawn and their sprites created, at normal speed.</summary>
    private const double LookaheadSeconds = 2.5;

    /// <summary>Sprites created per tick while a time bucket is brought in ahead of its time.</summary>
    private const int SpawnsPerTick = 48;

    private const int PooledSprites = 512;

    /// <summary>The clock is re-anchored rather than steered beyond this error while playing.</summary>
    private const double JumpSeconds = 0.35;

    /// <summary>The clock is re-anchored beyond this error while playback is held: the position is exact then.</summary>
    private const double HeldJumpSeconds = 0.06;

    /// <summary>The share of an error taken out per second, by running the clock that much faster or slower.</summary>
    private const double SteerGain = 0.5;
    private const double MaxSteer = 0.05;
    private const double SteerDeadband = 0.004;

    private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(33);
    private static readonly TimeSpan SharpenDelay = TimeSpan.FromMilliseconds(400);

    private readonly Func<long, DanmakuClockState> _readClock;
    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _tick;
    private readonly DispatcherQueueTimer _sharpen;
    private readonly Compositor _compositor;
    private readonly ContainerVisual _root;
    private readonly ContainerVisual[] _kindLayers = new ContainerVisual[3];
    private readonly CompositionPropertySet _clock;
    private readonly CompositionEasingFunction _linear;
    private readonly ExpressionAnimation _scrollX;
    private readonly ExpressionAnimation _fixedOpacity;
    private readonly ExpressionAnimation _advancedOffset;
    private readonly ExpressionAnimation _advancedOpacity;
    private readonly Dictionary<int, Bucket> _buckets = [];
    private readonly List<int> _scratch = [];
    private readonly Stack<Sprite> _pool = new();

    private DanmakuLayoutResult? _layout;
    private bool _enabled = true;
    private bool _suspended;
    private bool _tickQueued;

    // Viewport, in DIPs of the host element.
    private Rect _viewport;
    private double _rasterizationScale = 1;

    /// <summary>Viewport width in physical pixels that danmaku are drawn for.</summary>
    private double _drawnWidth;

    public DanmakuLayer(UIElement host, Func<long, DanmakuClockState> readClock)
    {
        _readClock = readClock;
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        _compositor = ElementCompositionPreview.GetElementVisual(host).Compositor;

        _root = _compositor.CreateContainerVisual();
        _root.Clip = _compositor.CreateInsetClip();
        _root.IsVisible = false;
        for (var i = 0; i < _kindLayers.Length; i++)
        {
            // Scrolling danmaku lie under fixed ones, advanced ones on top.
            _kindLayers[i] = _compositor.CreateContainerVisual();
            _root.Children.InsertAtTop(_kindLayers[i]);
        }
        ElementCompositionPreview.SetElementChildVisual(host, _root);

        _clock = _compositor.CreatePropertySet();
        _clock.InsertScalar("A", 0);
        _clock.InsertScalar("B", 0);
        _clock.InsertScalar("G", 0);
        _linear = _compositor.CreateLinearEasingFunction();

        // Seconds since the danmaku appeared; the clock and the start time are both taken modulo the period.
        var age = string.Create(CultureInfo.InvariantCulture, $"Mod(clock.B + clock.G * clock.A - t0 + {Period * 2:0.0}, {Period:0.0})");
        const string Hidden = "-100000.0";
        _scrollX = Expression($"{age} < dur ? x0 + {age} * v : {Hidden}");
        _fixedOpacity = Expression($"{age} < dur ? alpha : 0.0");
        var moved = $"Clamp(({age} - delay) / mdur, 0.0, 1.0)";
        _advancedOffset = Expression($"{age} < dur ? Vector3(x0 + dx * {moved}, y0 + dy * {moved}, 0.0) : Vector3({Hidden}, 0.0, 0.0)");
        _advancedOpacity = Expression($"(a0 + da * Clamp({age} / dur, 0.0, 1.0)) * alpha");

        _tick = _dispatcher.CreateTimer();
        _tick.Interval = TickInterval;
        _tick.Tick += (_, _) => Tick();
        _sharpen = _dispatcher.CreateTimer();
        _sharpen.Interval = SharpenDelay;
        _sharpen.IsRepeating = false;
        _sharpen.Tick += (_, _) =>
        {
            _drawnWidth = _viewport.Width * _rasterizationScale;
            RequestTick();
        };
    }

    private ExpressionAnimation Expression(string text)
    {
        var animation = _compositor.CreateExpressionAnimation(text);
        animation.SetReferenceParameter("clock", _clock);
        return animation;
    }

    private bool IsActive => _enabled && !_suspended && _layout is not null && _viewport.Width > 0 && _viewport.Height > 0;

    #region Inputs

    /// <summary>The danmaku switch of the player. Turning it off releases every sprite and drawing.</summary>
    public bool IsEnabled
    {
        get => _enabled;
        set
        {
            if (_enabled != value)
            {
                _enabled = value;
                OnActiveChanged();
            }
        }
    }

    /// <summary>True while nothing can be seen (the window is hidden): the layer then holds no sprites and does no work.</summary>
    public bool IsSuspended
    {
        get => _suspended;
        set
        {
            if (_suspended != value)
            {
                _suspended = value;
                OnActiveChanged();
            }
        }
    }

    /// <summary>
    /// Shows <paramref name="layout"/> from now on. Time buckets whose danmaku are the same as before stay as they
    /// are; a changed one keeps showing until its replacement has been drawn. Null clears the layer.
    /// </summary>
    public void SetLayout(DanmakuLayoutResult? layout)
    {
        var wasActive = IsActive;
        _layout = layout;
        if (layout is null)
        {
            DestroyBuckets();
        }
        else
        {
            CommitDrawnWidth();
        }
        if (IsActive != wasActive)
        {
            OnActiveChanged();
        }
        else
        {
            RequestTick();
        }
    }

    /// <summary>
    /// Places the layer over the video rectangle: <paramref name="viewport"/> in DIPs of the host element,
    /// <paramref name="rasterizationScale"/> physical pixels per DIP. The layout is scaled to the width of the
    /// rectangle and clipped to it, so this may be called on every frame of a transition; text is drawn again at
    /// the new size once the rectangle has stopped changing.
    /// </summary>
    public void SetViewport(Rect viewport, double rasterizationScale)
    {
        if (viewport == _viewport && rasterizationScale == _rasterizationScale)
        {
            return;
        }
        var wasActive = IsActive;
        _viewport = viewport;
        _rasterizationScale = rasterizationScale > 0 ? rasterizationScale : 1;
        _root.Offset = new Vector3(Snap(viewport.X), Snap(viewport.Y), 0);
        _root.Size = new Vector2((float)viewport.Width, (float)viewport.Height);
        foreach (var bucket in _buckets.Values)
        {
            for (var b = bucket; b is not null; b = b.Next)
            {
                ApplyScale(b);
            }
        }

        if (IsActive != wasActive)
        {
            CommitDrawnWidth();
            OnActiveChanged();
        }
        else if (_buckets.Count == 0)
        {
            CommitDrawnWidth();
        }
        else if (Math.Abs((viewport.Width * _rasterizationScale / Math.Max(1, _drawnWidth)) - 1) > 0.02)
        {
            _sharpen.Stop();
            _sharpen.Start();
        }
    }

    /// <summary>Has the layer look at the playback clock now rather than at its next tick. Any thread.</summary>
    public void RequestTick()
    {
        if (_dispatcher.HasThreadAccess)
        {
            QueueTick();
        }
        else
        {
            _dispatcher.TryEnqueue(QueueTick);
        }
    }

    private void QueueTick()
    {
        if (!_tickQueued)
        {
            _tickQueued = true;
            _dispatcher.TryEnqueue(() =>
            {
                _tickQueued = false;
                Tick();
            });
        }
    }

    private void CommitDrawnWidth()
    {
        _sharpen.Stop();
        _drawnWidth = _viewport.Width * _rasterizationScale;
    }

    private float Snap(double dips) => (float)(Math.Round(dips * _rasterizationScale) / _rasterizationScale);

    private void OnActiveChanged()
    {
        if (IsActive)
        {
            _root.IsVisible = true;
            _anchored = false;
            _tick.Start();
            Tick();
        }
        else
        {
            _tick.Stop();
            _sharpen.Stop();
            _root.IsVisible = false;
            DestroyBuckets();
            // The clock stops with its probes; the next activation anchors it again.
            _clockEpoch++;
            DropProbes();
            _clock.StopAnimation("A");
            _anchored = false;
            _running = false;
        }
    }

    #endregion

    #region Clock

    // The playback time sprites see is B + G * A, taken modulo the period. A is a scalar that a key frame animation
    // moves at one unit per second of animation time; B and G are plain scalars. A cannot be read back, and it
    // does not keep wall time: animations advance by whole milliseconds per frame, which at 120 Hz makes them 4 %
    // slow. Animation time is therefore measured: probe animations started in the same commit as A, each delayed
    // until the previous one ends, report their completion, and every report says how far animation time, and
    // with it A, has got. Speed is changed by setting G and, with it, B so that the time is the same at the
    // moment of the change. That takes effect with the UI thread's next commit, whenever that is, and moves what
    // is on screen only by the change of speed times the error in guessing that moment: nothing for a steering
    // correction of a percent, a pixel when playback pauses or resumes.

    /// <summary>Animation seconds between two probe completions.</summary>
    private const double ProbeSeconds = 0.5;
    private const int ProbesPerChain = 64;

    /// <summary>Probe intervals a chain must span before its measurement of the rate replaces an earlier one.</summary>
    private const int RateBaseline = 8;

    /// <summary>Probe intervals the rate is measured over.</summary>
    private const int RateWindow = 16;

    /// <summary>
    /// Animation seconds after which the clock is started over: single precision keeps A exact to a tenth of a
    /// millisecond up to here.
    /// </summary>
    private const float AnimationSpan = 1024;

    /// <summary>A clock that has been still for this long has its animation stopped, so that the compositor can rest.</summary>
    private static readonly TimeSpan StillAfter = TimeSpan.FromSeconds(2);

    /// <summary>Shortest time between two changes of speed made only to steer.</summary>
    private static readonly TimeSpan SteerInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>Animation seconds per second of wall time, as last measured; the same for every layer.</summary>
    private static double s_animationRate = 1;
    private static bool s_animationRateMeasured;

    private readonly double[] _residuals = new double[3];
    private int _residualCount;
    private ProbeChain? _chain;

    // Animation time: _animationRef seconds at _animationAt.
    private double _animationRef;
    private long _animationAt;

    // What the compositor has been given: the time shown is _offset + _gain * (animation time).
    private double _offset;
    private double _gain;

    /// <summary>Whole periods left out of <see cref="_offset"/>; sprites see the time modulo the period.</summary>
    private double _periods;

    /// <summary>Time from a call to the compositor taking it, as last observed, in seconds.</summary>
    private double _commitDelay = 0.02;

    private bool _anchored;
    private bool _running;

    /// <summary>The clock has a plain value rather than an animation that holds it.</summary>
    private bool _still;
    private long _heldAt;
    private long _speedAt;
    private double _rate = 1;
    private double _steer = 1;
    private double _error;

    /// <summary>Bumped whenever the clock is given a value outright; reports about the clock before that are void.</summary>
    private int _clockEpoch;

    private sealed class ProbeChain(int epoch, double start, ContainerVisual visuals)
    {
        public int Epoch { get; } = epoch;

        /// <summary>Holds one empty visual per probe; a visual carries one animation in its life.</summary>
        public ContainerVisual Visuals { get; } = visuals;

        /// <summary>Animation time at which the chain started.</summary>
        public double Start { get; set; } = start;

        public bool Abandoned { get; set; }

        /// <summary>When each probe reported, or 0.</summary>
        public long[] ReportedAt { get; } = new long[ProbesPerChain];

        public int Reported { get; set; }
    }

    private double AnimationAt(long timestamp) =>
        _animationRef + (Stopwatch.GetElapsedTime(_animationAt, timestamp).TotalSeconds * s_animationRate);

    /// <summary>The playback time the compositor shows at <paramref name="timestamp"/>, as far as the layer can tell.</summary>
    private double ModelAt(long timestamp) =>
        (_periods * Period) + (_gain == 0 ? _offset : _offset + (_gain * AnimationAt(timestamp)));

    private void Tick()
    {
        if (!IsActive)
        {
            return;
        }
#if DEBUG
        var tickStarted = Stopwatch.GetTimestamp();
#endif
        var now = Stopwatch.GetTimestamp();
        var state = _readClock(now);
        if (!state.HasPosition)
        {
            // Between two files of one part (a stream swap): what is shown stays, still, until the player reports again.
            if (_running)
            {
                Hold(now);
            }
        }
        else
        {
            Follow(state, now);
        }
        if (_anchored && !_still)
        {
            if (AnimationAt(now) > AnimationSpan - 4 || (!_running && Stopwatch.GetElapsedTime(_heldAt, now) > StillAfter))
            {
                Anchor(ModelAt(now), _running, _rate, now);
            }
            else if (ModelAt(now) - (_periods * Period) >= Period * 2)
            {
                // A whole period less is the same time to every sprite.
                _periods++;
                _offset -= Period;
                _clock.InsertScalar("B", (float)_offset);
            }
        }
        if (_anchored)
        {
            if (_running && (_chain is null || _chain.Start + (ProbesPerChain * ProbeSeconds) - AnimationAt(now) < 1.5 * ProbeSeconds))
            {
                StartProbes(AnimationAt(now), now);
            }
            UpdateBuckets(ModelAt(now));
        }
#if DEBUG
        _stats?.OnTick(Stopwatch.GetElapsedTime(tickStarted).TotalMilliseconds);
#endif
    }

    /// <summary>
    /// Keeps the compositor's clock on the player's. Small errors are steered out by running the clock a few
    /// percent fast or slow, which cannot be seen; only a real discontinuity (a seek) moves it at once.
    /// </summary>
    private void Follow(DanmakuClockState state, long now)
    {
        var error = state.Position - ModelAt(now);
        if (!_anchored || Math.Abs(error) > (state.Held ? HeldJumpSeconds : JumpSeconds))
        {
            Anchor(state.Position, state.Running, state.Rate, now);
            return;
        }
        if (!state.Running)
        {
            if (_running)
            {
                Hold(now);
            }
            return;
        }
        if (!_running)
        {
            // After a stall the clock may be ahead of the picture; it waits for the picture instead of going back.
            if (error >= -0.03)
            {
                if (_still)
                {
                    Anchor(ModelAt(now), true, state.Rate, now);
                }
                else
                {
                    _running = true;
                    _rate = state.Rate;
                    _steer = 1;
                    _error = 0;
                    SetSpeed(_rate, now);
                }
            }
            return;
        }

        _error += 0.2 * (error - _error);
        var steer = Math.Abs(_error) < SteerDeadband ? 1 : 1 + Math.Clamp(_error * SteerGain, -MaxSteer, MaxSteer);
        if (state.Rate != _rate
            || (Math.Abs(steer - _steer) >= 0.002 && Stopwatch.GetElapsedTime(_speedAt, now) >= SteerInterval))
        {
            _rate = state.Rate;
            _steer = steer;
            SetSpeed(_rate * _steer, now);
        }
    }

    /// <summary>Starts the compositor's clock over at <paramref name="position"/>, running or still.</summary>
    private void Anchor(double position, bool running, double rate, long now)
    {
        var epoch = ++_clockEpoch;
        _anchored = true;
        _running = running;
        _still = !running;
        _heldAt = now;
        _speedAt = now;
        _rate = rate;
        _steer = 1;
        _error = 0;
        DropProbes();
        _residualCount = 0;

        // Animation time starts over with the animation.
        _animationRef = 0;
        _animationAt = now;
        _periods = Math.Floor(position / Period);
        _offset = position - (_periods * Period);
        _gain = running ? rate / s_animationRate : 0;
        _clock.InsertScalar("B", (float)_offset);
        _clock.InsertScalar("G", (float)_gain);
        if (!running)
        {
            _clock.StopAnimation("A");
            _clock.InsertScalar("A", 0);
            return;
        }
        var animation = _compositor.CreateScalarKeyFrameAnimation();
        animation.InsertKeyFrame(0, 0, _linear);
        animation.InsertKeyFrame(1, AnimationSpan, _linear);
        animation.Duration = TimeSpan.FromSeconds(AnimationSpan);
        _clock.StartAnimation("A", animation);
        StartProbes(0, now);
        _compositor.RequestCommitAsync().Completed = (_, _) =>
        {
            var committedAt = Stopwatch.GetTimestamp();
            _dispatcher.TryEnqueue(() =>
            {
                // The animation began when the compositor took the commit, not when it was asked for.
                if (epoch == _clockEpoch && _chain is { Reported: 0 })
                {
                    _animationRef -= AnimationAt(committedAt);
                }
            });
        };
    }

    /// <summary>Stops the clock where it is.</summary>
    private void Hold(long now)
    {
        _running = false;
        _heldAt = now;
        SetSpeed(0, now);
    }

    /// <summary>
    /// Has the clock go on at <paramref name="speed"/> seconds per second of wall time, from the time it shows
    /// when the compositor takes the change.
    /// </summary>
    private void SetSpeed(double speed, long now)
    {
        var animation = AnimationAt(now) + (_commitDelay * s_animationRate);
        var value = _offset + (_gain * animation);
        var periods = Math.Floor(value / Period);
        _periods += periods;
        _gain = speed / s_animationRate;
        _offset = value - (periods * Period) - (_gain * animation);
        _speedAt = now;
        _clock.InsertScalar("B", (float)_offset);
        _clock.InsertScalar("G", (float)_gain);
        _compositor.RequestCommitAsync().Completed = (_, _) =>
        {
            var delay = Stopwatch.GetElapsedTime(now).TotalSeconds;
            _dispatcher.TryEnqueue(() => _commitDelay += 0.2 * (Math.Clamp(delay, 0, 0.05) - _commitDelay));
        };
    }

    /// <summary>
    /// Starts a chain of probe animations, each as long as <see cref="ProbeSeconds"/> and delayed until the one
    /// before it has ended. They share one start, so the completion of the n-th says that animation time has
    /// advanced by exactly n probes since then.
    /// </summary>
    /// <param name="start">Animation time at which the chain starts.</param>
    private void StartProbes(double start, long now)
    {
        DropProbes();
        var visuals = _compositor.CreateContainerVisual();
        _root.Children.InsertAtBottom(visuals);
        var chain = _chain = new ProbeChain(_clockEpoch, start, visuals);
        for (var i = 0; i < ProbesPerChain; i++)
        {
            var visual = _compositor.CreateContainerVisual();
            visuals.Children.InsertAtTop(visual);
            var index = i;
            var batch = _compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            var probe = _compositor.CreateScalarKeyFrameAnimation();
            probe.InsertKeyFrame(0, 0, _linear);
            probe.InsertKeyFrame(1, 0.001f, _linear);
            probe.Duration = TimeSpan.FromSeconds(ProbeSeconds);
            probe.DelayTime = TimeSpan.FromSeconds(ProbeSeconds * i);
            visual.StartAnimation("Offset.X", probe);
            batch.End();
            batch.Completed += (_, _) => OnProbe(chain, index, Stopwatch.GetTimestamp());
        }
        if (start != 0)
        {
            // A chain started while the clock runs begins when the compositor takes the commit.
            _compositor.RequestCommitAsync().Completed = (_, _) =>
            {
                var committedAt = Stopwatch.GetTimestamp();
                _dispatcher.TryEnqueue(() =>
                {
                    if (!chain.Abandoned && chain.Epoch == _clockEpoch && chain.Reported == 0)
                    {
                        chain.Start = AnimationAt(committedAt);
                    }
                });
            };
        }
    }

    /// <summary>Ends the current chain; what its probes still report is ignored.</summary>
    private void DropProbes()
    {
        if (_chain is { } chain)
        {
            chain.Abandoned = true;
            _root.Children.Remove(chain.Visuals);
            foreach (var visual in chain.Visuals.Children)
            {
                visual.Dispose();
            }
            chain.Visuals.Dispose();
            _chain = null;
        }
    }

    private void OnProbe(ProbeChain chain, int index, long reportedAt)
    {
        if (chain.Abandoned || chain.Epoch != _clockEpoch)
        {
            return;
        }
        chain.Reported++;
        chain.ReportedAt[index] = reportedAt;

        // The rate of animation time, over the last seconds of the chain: a report is late by up to a frame or
        // so, which matters less the longer the stretch, while the rate changes when the display changes its
        // refresh rate.
        var first = index;
        while (first > 0 && index - first < RateWindow && chain.ReportedAt[first - 1] != 0)
        {
            first--;
        }
        var intervals = index - first;
        if (intervals > 0)
        {
            var rate = intervals * ProbeSeconds / Stopwatch.GetElapsedTime(chain.ReportedAt[first], reportedAt).TotalSeconds;
            if (rate is > 0.5 and < 1.5 && (intervals >= RateBaseline || !s_animationRateMeasured))
            {
                // The estimate of animation time stays where it is; only its speed changes.
                _animationRef = AnimationAt(reportedAt);
                _animationAt = reportedAt;
                s_animationRate = rate;
                s_animationRateMeasured |= intervals >= RateBaseline;
                if (_running && Math.Abs((_gain * rate) - (_rate * _steer)) > 0.002 * _rate)
                {
                    // The clock was set going with another rate in mind.
                    SetSpeed(_rate * _steer, reportedAt);
                }
            }
        }

        // A report comes a little after the fact, and much later when the UI thread is busy, so animation time
        // is at least where a report puts it. One that puts it ahead of the estimate is taken at once; the
        // estimate is moved back only as far as the last three reports agree it must be.
        var residual = chain.Start + ((index + 1) * ProbeSeconds) - AnimationAt(reportedAt);
        _residuals[_residualCount++ % _residuals.Length] = residual;
        var shift = residual;
        if (residual < 0)
        {
            shift = _residualCount >= _residuals.Length ? Math.Min(0, _residuals.Max()) : 0;
        }
        _animationRef += shift;
        for (var i = 0; i < _residuals.Length; i++)
        {
            _residuals[i] -= shift;
        }
#if DEBUG
        _stats?.OnProbe(residual);
#endif
    }

    #endregion

    #region Buckets

    private enum BucketState
    {
        /// <summary>Being drawn on a worker thread.</summary>
        Drawing,

        /// <summary>Drawn; the images are being decoded into surfaces.</summary>
        Loading,

        /// <summary>Surfaces are ready; sprites are created next.</summary>
        Ready,

        /// <summary>Every sprite exists.</summary>
        Live,
    }

    /// <summary>The danmaku that start within one stretch of the timeline, with their drawings and sprites.</summary>
    private sealed class Bucket(int index, DanmakuLayoutResult layout, DanmakuPlacement[] items, double threshold, double scale)
    {
        public int Index { get; } = index;

        public DanmakuLayoutResult Layout { get; set; } = layout;

        public DanmakuPlacement[] Items { get; } = items;

        /// <summary>Danmaku of the bucket that had ended by this time were left out.</summary>
        public double Threshold { get; } = threshold;

        /// <summary>Pixels per layout unit the bucket is drawn at.</summary>
        public double Scale { get; } = scale;

        public BucketState State { get; set; }

        public CancellationTokenSource Cancellation { get; } = new();

        public DanmakuRaster? Raster { get; set; }

        public LoadedImageSurface[] Surfaces { get; set; } = [];

        public int PendingSurfaces { get; set; }

        public ContainerVisual?[] Containers { get; } = new ContainerVisual?[3];

        public List<Sprite> Sprites { get; } = [];

        /// <summary>Index of the next danmaku to get its sprite.</summary>
        public int Spawned { get; set; }

        /// <summary>A newer version of the bucket that takes its place once drawn.</summary>
        public Bucket? Next { get; set; }
    }

    private readonly record struct Sprite(SpriteVisual Visual, CompositionSurfaceBrush Brush, DanmakuKind Kind);

    private void UpdateBuckets(double position)
    {
        var layout = _layout!;
        var first = DanmakuLayoutResult.BucketOf(position - layout.MaxDuration);
        var last = Math.Min(
            DanmakuLayoutResult.BucketOf(position + (LookaheadSeconds * Math.Max(1, _rate))), layout.BucketCount - 1);

        _scratch.Clear();
        foreach (var (index, bucket) in _buckets)
        {
            if (index < first || index > last || layout.BucketEnd(index) <= position)
            {
                _scratch.Add(index);
            }
        }
        foreach (var index in _scratch)
        {
            Destroy(_buckets[index]);
            _buckets.Remove(index);
        }

        // What is on screen now comes first, then what is about to enter.
        var current = Math.Clamp(DanmakuLayoutResult.BucketOf(position), first, Math.Max(first, last));
        for (var index = current; index >= first; index--)
        {
            Ensure(layout, index, position);
        }
        for (var index = current + 1; index <= last; index++)
        {
            Ensure(layout, index, position);
        }

        var budget = SpawnsPerTick;
        _scratch.Clear();
        _scratch.AddRange(_buckets.Keys);
        foreach (var index in _scratch)
        {
            var bucket = _buckets[index];
            if (bucket.Next is { State: BucketState.Ready or BucketState.Live } next)
            {
                // The old sprites go and the new ones come within one compositor commit.
                bucket.Next = null;
                Destroy(bucket);
                _buckets[index] = bucket = next;
                if (bucket.State == BucketState.Ready)
                {
                    Spawn(bucket, int.MaxValue);
                }
            }
            else if (bucket.State == BucketState.Ready && budget > 0)
            {
                // A bucket already on screen is completed at once; one brought in ahead of time is spread out.
                var due = bucket.Index * DanmakuLayoutResult.BucketSeconds <= position + 0.25;
                budget -= Spawn(bucket, due ? int.MaxValue : budget);
            }
        }
    }

    private void Ensure(DanmakuLayoutResult layout, int index, double position)
    {
        if (layout.BucketEnd(index) <= position)
        {
            return;
        }
        var scale = _drawnWidth / layout.Options.StageWidth;
        if (!_buckets.TryGetValue(index, out var bucket))
        {
            _buckets[index] = Create(layout, index, position, scale);
            return;
        }
        var newest = bucket.Next ?? bucket;
        if (Matches(newest, layout, scale))
        {
            return;
        }
        if (bucket.Sprites.Count == 0)
        {
            // Nothing of the bucket is on screen yet, so its drawing is dropped rather than finished.
            Destroy(bucket);
            _buckets[index] = Create(layout, index, bucket.Threshold, scale);
            return;
        }
        if (bucket.Next is { } stale)
        {
            Destroy(stale);
        }
        bucket.Next = Create(layout, index, newest.Threshold, scale);
    }

    private static bool Matches(Bucket bucket, DanmakuLayoutResult layout, double scale)
    {
        if (Math.Abs((bucket.Scale / scale) - 1) > 0.02)
        {
            return false;
        }
        if (ReferenceEquals(bucket.Layout, layout))
        {
            return true;
        }
        if (bucket.Layout.Options.StageWidth != layout.Options.StageWidth)
        {
            return false;
        }
        var i = 0;
        foreach (var item in layout.Bucket(bucket.Index))
        {
            if (item.End <= bucket.Threshold)
            {
                continue;
            }
            if (i >= bucket.Items.Length || !bucket.Items[i++].Equals(item))
            {
                return false;
            }
        }
        if (i != bucket.Items.Length)
        {
            return false;
        }
        bucket.Layout = layout;
        return true;
    }

    private Bucket Create(DanmakuLayoutResult layout, int index, double threshold, double scale)
    {
        var items = new List<DanmakuPlacement>();
        foreach (var item in layout.Bucket(index))
        {
            if (item.End > threshold)
            {
                items.Add(item);
            }
        }
        var bucket = new Bucket(index, layout, [.. items], threshold, scale);
        if (bucket.Items.Length == 0)
        {
            bucket.State = BucketState.Live;
            return bucket;
        }
        RasterQueue.Post(new RasterJob(bucket.Items, scale, bucket.Cancellation.Token, (raster, milliseconds) =>
            _dispatcher.TryEnqueue(() => OnDrawn(bucket, raster, milliseconds))));
        return bucket;
    }

    private void OnDrawn(Bucket bucket, DanmakuRaster? raster, double milliseconds)
    {
        if (bucket.Cancellation.IsCancellationRequested)
        {
            return;
        }
#if DEBUG
        _stats?.OnDrawn(bucket.Items.Length, raster?.Pages.Length ?? 0, milliseconds);
#endif
        if (raster is null || raster.Pages.Length == 0)
        {
            bucket.State = BucketState.Live;
            return;
        }
        bucket.Raster = raster;
        bucket.State = BucketState.Loading;
        bucket.PendingSurfaces = raster.Pages.Length;
        bucket.Surfaces = new LoadedImageSurface[raster.Pages.Length];
        for (var i = 0; i < raster.Pages.Length; i++)
        {
            // Decoding and the upload to the GPU happen off the UI thread.
            var surface = LoadedImageSurface.StartLoadFromStream(new MemoryStream(raster.Pages[i].Png).AsRandomAccessStream());
            bucket.Surfaces[i] = surface;
            surface.LoadCompleted += (_, _) =>
            {
                if (--bucket.PendingSurfaces == 0 && !bucket.Cancellation.IsCancellationRequested)
                {
                    bucket.State = BucketState.Ready;
                    QueueTick();
                }
            };
        }
    }

    /// <summary>Creates up to <paramref name="budget"/> sprites of the bucket; returns how many.</summary>
    private int Spawn(Bucket bucket, int budget)
    {
#if DEBUG
        var started = Stopwatch.GetTimestamp();
#endif
        var raster = bucket.Raster!;
        var created = 0;
        // Physical pixels per layout unit as shown now, for placing still edges on whole pixels.
        var shown = _viewport.Width * _rasterizationScale / bucket.Layout.Options.StageWidth;
        while (bucket.Spawned < bucket.Items.Length && created < budget)
        {
            var i = bucket.Spawned++;
            var info = raster.Sprites[i];
            if (info.Page < 0)
            {
                continue;
            }
            var item = bucket.Items[i];
            var page = raster.Pages[info.Page];
            var sprite = Rent(item.Kind);
            var k = info.Scale;

            // The page is stretched over the sprite, enlarged until the region alone covers it, and moved so that
            // the region starts at the sprite's origin; this does not depend on the size the surface reports.
            sprite.Brush.Surface = bucket.Surfaces[info.Page];
            sprite.Brush.TransformMatrix =
                Matrix3x2.CreateScale((float)page.Width / info.Width, (float)page.Height / info.Height)
                * Matrix3x2.CreateTranslation(-info.X / k, -info.Y / k);
            sprite.Visual.Size = new Vector2(info.Width / k, info.Height / k);

            var t0 = (float)(((item.Start % Period) + Period) % Period);
            var y = (float)(Math.Round((item.Y - (info.AnchorY / k)) * shown) / shown);
            switch (item.Kind)
            {
                case DanmakuKind.Scroll:
                    sprite.Visual.Offset = new Vector3(-100000, y, 0);
                    sprite.Visual.Opacity = (float)item.Opacity;
                    _scrollX.SetScalarParameter("t0", t0);
                    _scrollX.SetScalarParameter("dur", (float)item.Duration);
                    _scrollX.SetScalarParameter("x0", (float)(item.X - (info.AnchorX / k)));
                    _scrollX.SetScalarParameter("v", (float)((item.ToX - item.X) / item.Duration));
                    sprite.Visual.StartAnimation("Offset.X", _scrollX);
                    break;

                case DanmakuKind.Fixed:
                    var x = (float)(Math.Round((item.X - (info.CenterX / k)) * shown) / shown);
                    sprite.Visual.Offset = new Vector3(x, y, 0);
                    _fixedOpacity.SetScalarParameter("t0", t0);
                    _fixedOpacity.SetScalarParameter("dur", (float)item.Duration);
                    _fixedOpacity.SetScalarParameter("alpha", (float)item.Opacity);
                    sprite.Visual.StartAnimation("Opacity", _fixedOpacity);
                    break;

                default:
                    var anchor = new Vector3(info.AnchorX / k, info.AnchorY / k, 0);
                    if (item.RotateZ != 0 || item.RotateY != 0)
                    {
                        sprite.Visual.TransformMatrix =
                            Matrix4x4.CreateTranslation(-anchor)
                            * Matrix4x4.CreateRotationY((float)(item.RotateY * Math.PI / 180))
                            * Matrix4x4.CreateRotationZ((float)(item.RotateZ * Math.PI / 180))
                            * Matrix4x4.CreateTranslation(anchor);
                    }
                    foreach (var animation in (ReadOnlySpan<ExpressionAnimation>)[_advancedOffset, _advancedOpacity])
                    {
                        animation.SetScalarParameter("t0", t0);
                        animation.SetScalarParameter("dur", (float)item.Duration);
                    }
                    _advancedOffset.SetScalarParameter("x0", (float)(item.X - anchor.X));
                    _advancedOffset.SetScalarParameter("y0", (float)(item.Y - anchor.Y));
                    _advancedOffset.SetScalarParameter("dx", (float)(item.ToX - item.X));
                    _advancedOffset.SetScalarParameter("dy", (float)(item.ToY - item.Y));
                    _advancedOffset.SetScalarParameter("delay", (float)item.MoveDelay);
                    _advancedOffset.SetScalarParameter("mdur", (float)item.MoveDuration);
                    _advancedOpacity.SetScalarParameter("a0", (float)item.AlphaFrom);
                    _advancedOpacity.SetScalarParameter("da", (float)(item.AlphaTo - item.AlphaFrom));
                    _advancedOpacity.SetScalarParameter("alpha", (float)item.Opacity);
                    sprite.Visual.StartAnimation("Offset", _advancedOffset);
                    sprite.Visual.StartAnimation("Opacity", _advancedOpacity);
                    break;
            }

            var container = bucket.Containers[(int)item.Kind];
            if (container is null)
            {
                container = bucket.Containers[(int)item.Kind] = _compositor.CreateContainerVisual();
                ApplyScale(bucket);
                _kindLayers[(int)item.Kind].Children.InsertAtTop(container);
            }
            container.Children.InsertAtTop(sprite.Visual);
            bucket.Sprites.Add(sprite);
            created++;
        }
        if (bucket.Spawned >= bucket.Items.Length)
        {
            bucket.State = BucketState.Live;
        }
#if DEBUG
        _stats?.OnSpawned(created, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
#endif
        return created;
    }

    /// <summary>Maps the bucket's layout units onto the viewport.</summary>
    private void ApplyScale(Bucket bucket)
    {
        var scale = (float)(_viewport.Width / bucket.Layout.Options.StageWidth);
        foreach (var container in bucket.Containers)
        {
            if (container is not null)
            {
                container.Scale = new Vector3(scale, scale, 1);
            }
        }
    }

    private Sprite Rent(DanmakuKind kind)
    {
        if (_pool.TryPop(out var pooled))
        {
            return pooled with { Kind = kind };
        }
        var brush = _compositor.CreateSurfaceBrush();
        brush.Stretch = CompositionStretch.Fill;
        var visual = _compositor.CreateSpriteVisual();
        visual.Brush = brush;
        return new Sprite(visual, brush, kind);
    }

    private void Destroy(Bucket bucket)
    {
        for (var b = bucket; b is not null; b = b.Next)
        {
            b.Cancellation.Cancel();
            for (var i = 0; i < b.Containers.Length; i++)
            {
                if (b.Containers[i] is { } container)
                {
                    _kindLayers[i].Children.Remove(container);
                    container.Children.RemoveAll();
                    container.Dispose();
                    b.Containers[i] = null;
                }
            }
            foreach (var sprite in b.Sprites)
            {
                switch (sprite.Kind)
                {
                    case DanmakuKind.Scroll:
                        sprite.Visual.StopAnimation("Offset.X");
                        sprite.Visual.Opacity = 1;
                        break;
                    case DanmakuKind.Fixed:
                        sprite.Visual.StopAnimation("Opacity");
                        sprite.Visual.Opacity = 1;
                        break;
                    default:
                        sprite.Visual.StopAnimation("Offset");
                        sprite.Visual.StopAnimation("Opacity");
                        sprite.Visual.Opacity = 1;
                        sprite.Visual.TransformMatrix = Matrix4x4.Identity;
                        break;
                }
                sprite.Brush.Surface = null;
                if (_pool.Count < PooledSprites)
                {
                    _pool.Push(sprite);
                }
                else
                {
                    sprite.Visual.Dispose();
                    sprite.Brush.Dispose();
                }
            }
            b.Sprites.Clear();
            foreach (var surface in b.Surfaces)
            {
                surface?.Dispose();
            }
            b.Surfaces = [];
            b.Raster = null;
        }
        bucket.Next = null;
    }

    private void DestroyBuckets()
    {
        foreach (var bucket in _buckets.Values)
        {
            Destroy(bucket);
        }
        _buckets.Clear();
    }

    #endregion

    #region Drawing queue

    private sealed record RasterJob(DanmakuPlacement[] Items, double Scale, CancellationToken Cancellation, Action<DanmakuRaster?, double> Completed);

    /// <summary>Two threads that draw time buckets, shared by every layer.</summary>
    private static class RasterQueue
    {
        private static readonly Channel<RasterJob> Jobs = Channel.CreateUnbounded<RasterJob>();

        static RasterQueue()
        {
            for (var i = 0; i < 2; i++)
            {
                _ = Task.Factory.StartNew(Run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }
        }

        public static void Post(RasterJob job) => Jobs.Writer.TryWrite(job);

        private static async Task Run()
        {
            DanmakuRasterizer? rasterizer = null;
            await foreach (var job in Jobs.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                if (job.Cancellation.IsCancellationRequested)
                {
                    continue;
                }
                DanmakuRaster? raster = null;
                var started = Stopwatch.GetTimestamp();
                try
                {
                    rasterizer ??= new DanmakuRasterizer();
                    raster = rasterizer.Render(job.Items, job.Scale, job.Cancellation);
                }
                catch (OperationCanceledException)
                {
                    continue;
                }
                catch (Exception ex) when (ex is InvalidOperationException or ExternalException or OutOfMemoryException)
                {
                    // The bucket stays empty; the next change of layout or size draws it again.
                }
                job.Completed(raster, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
        }
    }

    #endregion

#if DEBUG
    #region Statistics

    private Stats? _stats;

    /// <summary>
    /// Debug builds: measures the layer while it runs and reports to <paramref name="log"/> every five seconds:
    /// the intervals between UI frames, the cost of the layer's own work on the UI thread, and its load.
    /// </summary>
    public void EnableStatistics(Action<string> log)
    {
        if (_stats is null)
        {
            _stats = new Stats(this, log);
            CompositionTarget.Rendering += _stats.OnFrame;
        }
    }

    private sealed class Stats(DanmakuLayer layer, Action<string> log)
    {
        private readonly List<double> _frames = [];
        private long _lastFrame;
        private long _reportAt = Stopwatch.GetTimestamp();
        private double _tickTotal, _tickMax, _spawnTotal, _spawnMax, _drawTotal, _drawMax;
        private int _ticks, _spawned, _drawnItems, _drawnPages, _drawnBuckets, _probes;
        private double _probeMin = double.MaxValue, _probeMax = double.MinValue;

        public void OnTick(double milliseconds)
        {
            _ticks++;
            _tickTotal += milliseconds;
            _tickMax = Math.Max(_tickMax, milliseconds);
        }

        public void OnSpawned(int count, double milliseconds)
        {
            _spawned += count;
            _spawnTotal += milliseconds;
            _spawnMax = Math.Max(_spawnMax, milliseconds);
        }

        public void OnProbe(double residual)
        {
            _probes++;
            _probeMin = Math.Min(_probeMin, residual);
            _probeMax = Math.Max(_probeMax, residual);
        }

        public void OnDrawn(int items, int pages, double milliseconds)
        {
            _drawnBuckets++;
            _drawnItems += items;
            _drawnPages += pages;
            _drawTotal += milliseconds;
            _drawMax = Math.Max(_drawMax, milliseconds);
        }

        public void OnFrame(object? sender, object e)
        {
            var now = Stopwatch.GetTimestamp();
            if (!layer.IsActive)
            {
                _lastFrame = 0;
                _reportAt = now;
                return;
            }
            if (_lastFrame != 0)
            {
                _frames.Add(Stopwatch.GetElapsedTime(_lastFrame, now).TotalMilliseconds);
            }
            _lastFrame = now;
            if (Stopwatch.GetElapsedTime(_reportAt, now).TotalSeconds < 5 || _frames.Count == 0)
            {
                return;
            }

            _frames.Sort();
            double Percentile(double p) => _frames[Math.Min(_frames.Count - 1, (int)(p * _frames.Count))];
            var median = Percentile(0.5);
            var late = _frames.Count(f => f > median * 1.5);
            int sprites = 0, buckets = 0;
            foreach (var bucket in layer._buckets.Values)
            {
                buckets++;
                sprites += bucket.Sprites.Count;
            }
            var probes = _probes > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{_probes} probes off by {_probeMin * 1000:0.0}..{_probeMax * 1000:0.0} ms")
                : "no probes";
            log(string.Create(CultureInfo.InvariantCulture,
                $"stats: frames {_frames.Count} median {median:0.00} p95 {Percentile(0.95):0.00} p99 {Percentile(0.99):0.00} max {_frames[^1]:0.0} ms, over 1.5x median {late}; "
                + $"sprites {sprites} in {buckets} buckets; ticks {_ticks} avg {_tickTotal / Math.Max(1, _ticks):0.000} max {_tickMax:0.00} ms; "
                + $"spawned {_spawned} in {_spawnTotal:0.0} ms (max {_spawnMax:0.00}); drew {_drawnItems} danmaku in {_drawnBuckets} buckets, {_drawnPages} pages, {_drawTotal:0} ms (max {_drawMax:0}); "
                + $"clock error {layer._error * 1000:0.0} ms steer {(layer._steer - 1) * 100:0.0}% {(layer._running ? "running" : "held")}, animation rate {s_animationRate:0.0000}, {probes}"));
            _frames.Clear();
            _reportAt = now;
            _tickTotal = _tickMax = _spawnTotal = _spawnMax = _drawTotal = _drawMax = 0;
            _ticks = _spawned = _drawnItems = _drawnPages = _drawnBuckets = _probes = 0;
            _probeMin = double.MaxValue;
            _probeMax = double.MinValue;
        }
    }

    #endregion
#endif
}
