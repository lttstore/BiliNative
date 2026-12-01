using System.ComponentModel;
using BiliNative.App.Services;
using BiliNative.Network;
using BiliNative.Network.Apis;
using BiliNative.Network.Models;
using BiliNative.Player;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Foundation;

namespace BiliNative.App.Player;

/// <summary>
/// Loads the danmaku of the part being played and shows them in a <see cref="DanmakuLayer"/> over the video.
/// Segments are fetched starting at the playhead; every change of data, settings or video geometry produces a new
/// layout, which the layer takes over without interrupting what is on screen. The layer moves the danmaku by a
/// clock that follows mpv's playback position (<see cref="DanmakuClock"/>).
/// </summary>
internal sealed class DanmakuController
{
    private const int MaxConcurrentFetches = 2;

    /// <summary>
    /// Player-area height (DIP) of the default player window. When danmaku scale with the screen, they have their
    /// nominal CSS size at this height and grow or shrink proportionally with the player area.
    /// </summary>
    private const double ReferenceStageHeight = 614;

    /// <summary>Time a scrolling danmaku takes to cross the video for each speed step (极慢..极快).</summary>
    private static readonly double[] ScrollSeconds = [16, 32 / 3.0, 8, 16 / 3.0, 4];

    /// <summary>
    /// Playback seconds between a change of style and the first danmaku shown in it: the danmaku about to enter
    /// have been drawn already, and the new layout must be drawn before it replaces them.
    /// </summary>
    private const double StyleLeadSeconds = 0.5;

    private static readonly TimeSpan SettingsDelay = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan SegmentDelay = TimeSpan.FromSeconds(1);

    /// <summary>
    /// A rebuild that keeps being put off, by a slider being dragged or by a picture whose size keeps changing, is
    /// held back no longer than this from the first request.
    /// </summary>
    private static readonly TimeSpan RebuildDeadline = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan AspectPollInterval = TimeSpan.FromSeconds(1);

    private readonly PlayerViewModel _vm;
    private readonly MpvPlayer _mpv;
    private readonly BiliClient _bili;
    private readonly DispatcherQueue _dispatcher;
    private readonly AppWindow _window;
    private readonly FrameworkElement _host;
    private readonly FrameworkElement _videoHost;
    private readonly DanmakuClock _clock = new();
    private readonly DanmakuLayer _layer;
    private readonly DispatcherQueueTimer _rebuildTimer;
    private readonly DispatcherQueueTimer _aspectTimer;

    // UI thread.
    private PartState? _part;
    private CancellationTokenSource? _fetchCts;
    private bool _rebuildOnShow;

    /// <summary>Counts parts, so that a layout built for the part that was left is dropped.</summary>
    private int _generation;

    /// <summary>A layout is being built; another request waits for it and then builds from what is current.</summary>
    private bool _building;
    private bool _rebuildAgain;
    private long _rebuildDueBy;
    private Stage _stage = Stage.Fallback;
    private Stage _builtStage = Stage.Fallback;
    /// <summary>Where a caller has put the picture, in DIPs of the window's content; null while the layout places the danmaku.</summary>
    private Rect? _takenViewport;

    // Danmaku mask (智能防挡弹幕), UI thread except where noted.
    private CancellationTokenSource? _maskCts;
    private DanmakuMaskSource? _maskSource;
    private DanmakuMaskTimeline? _maskTimeline;

    /// <summary>
    /// Styles of the part's danmaku by the time they appear. A change of style applies to the danmaku that
    /// appear from shortly after it; those already on screen keep theirs until they leave.
    /// </summary>
    private readonly List<DanmakuStyleChange> _styles = [];

    // Shared with background work.
    private double _position;

    /// <summary>
    /// The playhead was here when the style last changed; going back before it would show danmaku in styles that
    /// are no longer chosen, so the styles are then merged into the current one.
    /// </summary>
    private double _styleFloor = double.NegativeInfinity;
    private double _videoAspect = 16 / 9.0;

    /// <param name="host">Element the danmaku are drawn in; it lies over the video, under the player controls.</param>
    /// <param name="videoHost">Element whose bounds are those of the video surface.</param>
    public DanmakuController(
        PlayerViewModel vm, MpvPlayer mpv, BiliClient bili, DispatcherQueue dispatcher, AppWindow window,
        FrameworkElement host, FrameworkElement videoHost)
    {
        _vm = vm;
        _mpv = mpv;
        _bili = bili;
        _dispatcher = dispatcher;
        _window = window;
        _host = host;
        _videoHost = videoHost;

        _layer = new DanmakuLayer(host, _clock.Read)
        {
            IsEnabled = vm.IsDanmakuEnabled,
            IsSuspended = !window.IsVisible,
        };
        _clock.Changed += _layer.RequestTick;
#if DEBUG
        if (StressPerSecond > 0 || Environment.GetEnvironmentVariable("BILINATIVE_DANMAKU_STATS") == "1")
        {
            _layer.EnableStatistics(static message => AppLog.Write("danmaku", message));
        }
#endif

        _rebuildTimer = dispatcher.CreateTimer();
        _rebuildTimer.IsRepeating = false;
        _rebuildTimer.Tick += (_, _) => Rebuild();
        _aspectTimer = dispatcher.CreateTimer();
        _aspectTimer.Interval = AspectPollInterval;
        _aspectTimer.Tick += (_, _) => PollAspect();

        vm.PropertyChanged += OnViewModelChanged;
        vm.DanmakuSent += OnDanmakuSent;
        mpv.PositionChanged += seconds =>
        {
            Volatile.Write(ref _position, seconds);
            _clock.ReportPosition(seconds);
            if (seconds < Volatile.Read(ref _styleFloor))
            {
                _dispatcher.TryEnqueue(CollapseStyles);
            }
        };
        mpv.PauseChanged += _clock.ReportPaused;
        mpv.BufferingChanged += _clock.ReportBuffering;
        mpv.SeekingChanged += _clock.ReportSeeking;
        mpv.SpeedChanged += _clock.ReportRate;
        mpv.FileLoaded += () =>
        {
            _clock.ReportFileLoaded();
            PollAspect();
            _dispatcher.TryEnqueue(EnsureFetching);
        };
        mpv.FileEnded += (_, _) => _clock.ReportFileEnded();
        mpv.PlaybackRestarted += () =>
        {
            PollAspect();
            _layer.RequestTick();
            _dispatcher.TryEnqueue(EnsureFetching);
        };
        videoHost.LayoutUpdated += (_, _) =>
        {
            UpdateViewport();
            PlaceTakenViewport();
        };
        window.Changed += (sender, args) =>
        {
            if (args.DidVisibilityChange)
            {
                OnVisibilityChanged(sender.IsVisible);
            }
        };
        window.Destroying += (_, _) =>
        {
            _rebuildTimer.Stop();
            _aspectTimer.Stop();
            CancelFetching();
            ReleaseMask();
            _layer.IsSuspended = true;
        };

        _ = Task.Run(RemoveLegacyCache);
        if (window.IsVisible)
        {
            _aspectTimer.Start();
        }
        UpdatePart();
    }

    #region View model

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerViewModel.CurrentCid):
            case nameof(PlayerViewModel.Duration):
            case nameof(PlayerViewModel.Detail):
                UpdatePart();
                break;
            case nameof(PlayerViewModel.IsDanmakuEnabled):
                _layer.IsEnabled = _vm.IsDanmakuEnabled;
                break;
            case nameof(PlayerViewModel.DanmakuScaleWithScreen):
                UpdateViewport();
                break;
            case nameof(PlayerViewModel.DanmakuSmartShield):
            case nameof(PlayerViewModel.PartInfo):
                UpdateMask();
                break;
            case nameof(PlayerViewModel.BlockScroll):
            case nameof(PlayerViewModel.BlockTopBottom):
            case nameof(PlayerViewModel.BlockColor):
            case nameof(PlayerViewModel.BlockAdvanced):
            case nameof(PlayerViewModel.DanmakuAreaIndex):
            case nameof(PlayerViewModel.DanmakuOpacity):
            case nameof(PlayerViewModel.DanmakuFontScale):
            case nameof(PlayerViewModel.DanmakuSpeedIndex):
            case nameof(PlayerViewModel.DanmakuAvoidSubtitle):
                if (_part is { HasBuild: true })
                {
                    ScheduleRebuild(SettingsDelay, restart: true);
                }
                break;
            case nameof(PlayerViewModel.AspectMode):
                PollAspect();
                break;
        }
    }

    /// <summary>
    /// A danmaku the account has just sent joins the part's layout right away, without waiting for the batching
    /// of segment loads; the segment that later brings it back from the server does not show it twice.
    /// </summary>
    private void OnDanmakuSent(long cid, DanmakuItem item)
    {
        if (_part is not { } part || part.Cid != cid)
        {
            return;
        }
        lock (part.Sync)
        {
            part.Own.Add(item);
        }
        part.HasBuild = true;
        Rebuild();
    }

    private void UpdatePart()
    {
        var cid = _vm.CurrentCid;
        if (_part is { } current && current.Cid != cid)
        {
            ResetPart();
        }
        UpdateMask();
        if (cid <= 0 || _vm.Duration <= 0)
        {
            return;
        }

        var count = DanmakuApi.GetSegmentCount(_vm.Duration);
        if (_part is null)
        {
            _part = new PartState(cid, _vm.Detail?.Aid ?? 0, count);
#if DEBUG
            if (StressPerSecond > 0)
            {
                _part.HasBuild = true;
                Rebuild();
                return;
            }
#endif
            EnsureFetching();
        }
        else if (_part.GrowTo(count))
        {
            EnsureFetching();
        }
    }

    private void ResetPart()
    {
        CancelFetching();
        _part = null;
        _rebuildOnShow = false;
        _rebuildTimer.Stop();
        _generation++;
        _rebuildAgain = false;
        _styles.Clear();
        Volatile.Write(ref _styleFloor, double.NegativeInfinity);
        // Positions of the file that is still playing belong to the part that is being left.
        _clock.Reset();
        _layer.SetLayout(null);
    }

    private void OnVisibilityChanged(bool visible)
    {
        _layer.IsSuspended = !visible;
        if (!visible)
        {
            CancelFetching();
            _aspectTimer.Stop();
            if (_rebuildTimer.IsRunning)
            {
                _rebuildTimer.Stop();
                _rebuildOnShow = true;
            }
            return;
        }

        _aspectTimer.Start();
        EnsureFetching();
        if (_rebuildOnShow)
        {
            _rebuildOnShow = false;
            Rebuild();
        }
    }

    #endregion

    #region Mask

    /// <summary>
    /// The mask for the video time <paramref name="seconds"/> (the clock the danmaku move by), where danmaku may
    /// show; null when smart shielding is off, the part has no mask or the data around that time is not loaded.
    /// May be called from any thread.
    /// </summary>
    public DanmakuMaskPicture? MaskAt(double seconds) => Volatile.Read(ref _maskTimeline)?.FrameAt(seconds);

    /// <summary>
    /// Brings the mask in line with the setting and the part: opened when smart shielding is on and the part's
    /// player information names a mask, dropped when it is off or the part has changed.
    /// </summary>
    private void UpdateMask()
    {
        var source = _vm.DanmakuSmartShield ? _vm.PartInfo?.DanmakuMask : null;
        if (source is null)
        {
            ReleaseMask();
            return;
        }
        if (_maskSource == source)
        {
            return;
        }
        ReleaseMask();
        var cts = _maskCts = new CancellationTokenSource();
        _maskSource = source;
        _ = Task.Run(() => LoadMaskAsync(source, cts.Token));
    }

    private void ReleaseMask()
    {
        _maskCts?.Cancel();
        _maskCts = null;
        _maskSource = null;
        Interlocked.Exchange(ref _maskTimeline, null)?.Dispose();
    }

    /// <summary>Opens the mask; a failure leaves the part without one.</summary>
    private async Task LoadMaskAsync(DanmakuMaskSource source, CancellationToken token)
    {
        try
        {
            await OpenMaskAsync(source, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is BiliApiException or HttpRequestException or OperationCanceledException)
        {
            AppLog.Write("danmaku", $"mask of cid {source.Cid} not available: {ex.Message}");
        }
    }

    /// <summary>Reads the segment table of <paramref name="source"/> and publishes the timeline over it.</summary>
    private async Task OpenMaskAsync(DanmakuMaskSource source, CancellationToken token)
    {
        var timeline = await DanmakuMaskTimeline.OpenAsync(
            _bili.Danmaku, source, static message => AppLog.Write("danmaku", message), token).ConfigureAwait(false);
        if (!_dispatcher.TryEnqueue(() =>
        {
            if (token.IsCancellationRequested)
            {
                timeline.Dispose();
            }
            else
            {
                Interlocked.Exchange(ref _maskTimeline, timeline)?.Dispose();
            }
        }))
        {
            timeline.Dispose();
        }
    }

    #endregion

    #region Fetching

    /// <summary>Starts fetch workers for missing segments: one until the first segment is in, then several.</summary>
    private void EnsureFetching()
    {
        if (_part is not { } part || !_window.IsVisible)
        {
            return;
        }
#if DEBUG
        if (StressPerSecond > 0)
        {
            return;
        }
#endif
        var cts = _fetchCts ??= new CancellationTokenSource();
        lock (part.Sync)
        {
            part.Failed.Clear();
            var target = part.Segments.Count == 0 ? 1 : MaxConcurrentFetches;
            while (part.Workers < target && part.HasPendingSegments)
            {
                part.Workers++;
                var epoch = part.Epoch;
                _ = Task.Run(() => FetchWorkerAsync(part, epoch, cts.Token));
            }
        }
    }

    private void CancelFetching()
    {
        _fetchCts?.Cancel();
        _fetchCts = null;
        if (_part is { } part)
        {
            lock (part.Sync)
            {
                part.Epoch++;
                part.Workers = 0;
                part.InFlight.Clear();
            }
        }
    }

    private async Task FetchWorkerAsync(PartState part, int epoch, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                int index;
                lock (part.Sync)
                {
                    index = part.NextSegment(DanmakuApi.GetSegmentIndex(Volatile.Read(ref _position)));
                    if (index < 0 || part.Epoch != epoch)
                    {
                        return;
                    }
                    part.InFlight.Add(index);
                }

                IReadOnlyList<DanmakuItem>? items = null;
                try
                {
                    items = await _bili.Danmaku.GetSegmentAsync(part.Cid, index, part.Aid > 0 ? part.Aid : null, token)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex) when (ex is BiliApiException or HttpRequestException or OperationCanceledException)
                {
                    // Failed segments are retried on the next seek, file load or window show.
                }

                lock (part.Sync)
                {
                    if (part.Epoch != epoch)
                    {
                        return;
                    }
                    part.InFlight.Remove(index);
                    if (items is null)
                    {
                        part.Failed.Add(index);
                        continue;
                    }
                    part.Segments[index] = items;
                }
                _dispatcher.TryEnqueue(() => OnSegmentLoaded(part));
            }
        }
        finally
        {
            lock (part.Sync)
            {
                if (part.Epoch == epoch)
                {
                    part.Workers--;
                }
            }
        }
    }

    private void OnSegmentLoaded(PartState part)
    {
        if (_part != part)
        {
            return;
        }
        EnsureFetching();
        if (!part.HasBuild)
        {
            // First data of the part: show it right away, later segments are batched.
            part.HasBuild = true;
            Rebuild();
        }
        else
        {
            ScheduleRebuild(SegmentDelay, restart: false);
        }
    }

    #endregion

    #region Layout

    private void ScheduleRebuild(TimeSpan delay, bool restart)
    {
        var now = Environment.TickCount64;
        if (_rebuildTimer.IsRunning)
        {
            if (!restart)
            {
                return;
            }
            delay = TimeSpan.FromMilliseconds(Math.Clamp(_rebuildDueBy - now, 1, delay.TotalMilliseconds));
        }
        else
        {
            _rebuildDueBy = now + (long)Math.Max(delay.TotalMilliseconds, RebuildDeadline.TotalMilliseconds);
        }
        _rebuildTimer.Stop();
        _rebuildTimer.Interval = delay;
        _rebuildTimer.Start();
    }

    /// <summary>
    /// Lays the part out again on a worker thread. A request while a layout is being built is taken up once it is
    /// done: dropping the one under way instead would leave the danmaku in their old style for as long as requests
    /// keep coming faster than a layout is built.
    /// </summary>
    private void Rebuild()
    {
        _rebuildTimer.Stop();
        if (_part is not { } part)
        {
            return;
        }
        if (_building)
        {
            _rebuildAgain = true;
            return;
        }
        _building = true;
        var generation = _generation;
        var stage = _stage;
        UpdateStyles();
        var options = new DanmakuLayoutOptions(
            stage.Width,
            stage.Height,
            [.. _styles],
            _vm.BlockScroll,
            _vm.BlockTopBottom,
            _vm.BlockColor,
            _vm.BlockAdvanced);
        var duration = _vm.Duration;
        _ = Task.Run(() =>
        {
            DanmakuLayoutResult? layout = null;
            try
            {
                layout = Build(part, options, duration);
            }
            finally
            {
                _dispatcher.TryEnqueue(() =>
                {
                    _building = false;
                    if (layout is not null && generation == _generation && _part == part)
                    {
                        _builtStage = stage;
                        _layer.SetLayout(layout);
                    }
                    if (_rebuildAgain)
                    {
                        _rebuildAgain = false;
                        Rebuild();
                    }
                });
            }
        });
    }

    private DanmakuStyle CurrentStyle() => new(
        _vm.DanmakuFontScale / 100.0,
        PlayerViewModel.DanmakuAreaSteps[Math.Clamp(_vm.DanmakuAreaIndex, 0, PlayerViewModel.DanmakuAreaSteps.Length - 1)] / 100.0,
        ScrollSeconds[Math.Clamp(_vm.DanmakuSpeedIndex, 0, ScrollSeconds.Length - 1)],
        Math.Clamp(_vm.DanmakuOpacity / 100.0, 0.1, 1),
        _vm.DanmakuAvoidSubtitle);

    /// <summary>Records the style chosen now, to apply to the danmaku that appear from shortly after the playhead.</summary>
    private void UpdateStyles()
    {
        var style = CurrentStyle();
        if (_styles.Count == 0)
        {
            _styles.Add(new DanmakuStyleChange(double.NegativeInfinity, style));
            return;
        }
        if (_styles[^1].Style == style)
        {
            return;
        }
        var position = Volatile.Read(ref _position);
        var change = new DanmakuStyleChange(position + (StyleLeadSeconds * Math.Max(1, _vm.Speed)), style);
        if (_styles.Count > 1 && change.From <= _styles[^1].From)
        {
            // The previous change has not reached the screen yet.
            _styles[^1] = change;
        }
        else
        {
            _styles.Add(change);
        }
        Volatile.Write(ref _styleFloor, position - 1);
    }

    /// <summary>After the playhead has gone back before the last change of style, every danmaku takes the current style.</summary>
    private void CollapseStyles()
    {
        if (_styles.Count <= 1 || Volatile.Read(ref _position) >= Volatile.Read(ref _styleFloor))
        {
            return;
        }
        var style = _styles[^1].Style;
        _styles.Clear();
        _styles.Add(new DanmakuStyleChange(double.NegativeInfinity, style));
        Volatile.Write(ref _styleFloor, double.NegativeInfinity);
        if (_part is { HasBuild: true })
        {
            Rebuild();
        }
    }

    private static DanmakuLayoutResult Build(PartState part, DanmakuLayoutOptions options, double duration)
    {
#if DEBUG
        if (StressPerSecond > 0)
        {
            var whole = options with
            {
                Styles = [.. options.Styles.Select(static change => change with { Style = change.Style with { AreaFraction = 1 } })],
            };
            return DanmakuLayout.Build(SyntheticDanmaku(duration, StressPerSecond), whole, stackOverlapping: true);
        }
#endif
        List<DanmakuItem> items;
        lock (part.Sync)
        {
            var total = 0;
            foreach (var segment in part.Segments.Values)
            {
                total += segment.Count;
            }
            items = new List<DanmakuItem>(total + part.Own.Count);
            if (part.Own.Count == 0)
            {
                foreach (var segment in part.Segments.Values)
                {
                    items.AddRange(segment);
                }
            }
            else
            {
                // The account's own danmaku are shown from the sent copy, not from the one a segment returns.
                var ownIds = part.Own.Select(static own => own.Id).ToHashSet();
                foreach (var segment in part.Segments.Values)
                {
                    foreach (var item in segment)
                    {
                        if (!ownIds.Contains(item.Id))
                        {
                            items.Add(item);
                        }
                    }
                }
                items.AddRange(part.Own);
            }
        }
        items.Sort(static (a, b) => a.ProgressMilliseconds != b.ProgressMilliseconds
            ? a.ProgressMilliseconds.CompareTo(b.ProgressMilliseconds)
            : a.Id.CompareTo(b.Id));
        return DanmakuLayout.Build(items, options);
    }

    #endregion

    #region Viewport

    /// <summary>
    /// Takes the placement of the danmaku from the caller: <paramref name="videoRectangle"/> is where the picture
    /// is, in DIPs of the window's content. Meant to be called on every frame of a transition that moves the
    /// picture; the danmaku are scaled with the rectangle and clipped to it. Null gives the placement back to the
    /// layout, which then also adapts the danmaku to the size the picture has ended up with.
    /// </summary>
    public void SetViewport(Rect? videoRectangle)
    {
        if (videoRectangle is not { } rectangle)
        {
            if (_takenViewport is not null)
            {
                _takenViewport = null;
                UpdateViewport();
            }
            return;
        }
        _takenViewport = rectangle;
        PlaceTakenViewport();
    }

    /// <summary>
    /// Puts the layer on the rectangle a caller has given. The layer is placed relative to its host, which the
    /// layout can move while the rectangle stands: this runs again after each layout pass.
    /// </summary>
    private void PlaceTakenViewport()
    {
        if (_takenViewport is not { } rectangle || _host.XamlRoot is not { } root)
        {
            return;
        }
        var origin = _host.TransformToVisual(null).TransformPoint(default);
        _layer.SetViewport(
            new Rect(rectangle.X - origin.X, rectangle.Y - origin.Y, rectangle.Width, rectangle.Height),
            root.RasterizationScale);
    }

    /// <summary>
    /// Places the layer over the picture as the layout shows it (the video fitted into the video area) and lays
    /// the danmaku out again when the stage that follows from it has changed.
    /// </summary>
    private void UpdateViewport()
    {
        if (_takenViewport is not null || _host.XamlRoot is not { } root || _videoHost.ActualWidth <= 0 || _videoHost.ActualHeight <= 0)
        {
            return;
        }
        var areaWidth = _videoHost.ActualWidth;
        var areaHeight = _videoHost.ActualHeight;
        var aspect = Volatile.Read(ref _videoAspect);
        var wide = areaWidth / areaHeight > aspect;
        var width = wide ? areaHeight * aspect : areaWidth;
        var height = wide ? areaHeight : areaWidth / aspect;
        var origin = _videoHost.TransformToVisual(_host).TransformPoint(default);
        _layer.SetViewport(
            new Rect(origin.X + ((areaWidth - width) / 2), origin.Y + ((areaHeight - height) / 2), width, height),
            root.RasterizationScale);

        // Layout units are CSS pixels of the official player: the video area maps to the reference height when
        // danmaku scale with the screen, otherwise one unit is one DIP.
        var unitsPerDip = _vm.DanmakuScaleWithScreen ? ReferenceStageHeight / areaHeight : 1;
        _stage = new Stage(
            Math.Max(160, (int)Math.Round(width * unitsPerDip)),
            Math.Max(90, (int)Math.Round(height * unitsPerDip)));
        if (_part is { HasBuild: true } && _stage.DiffersFrom(_builtStage))
        {
            ScheduleRebuild(SettingsDelay, restart: true);
        }
    }

    /// <summary>Reads the aspect ratio of the picture as mpv shows it, which follows the aspect setting of the player.</summary>
    private void PollAspect()
    {
        _ = Task.Run(() =>
        {
            try
            {
                var w = _mpv.GetPropertyDouble("osd-dimensions/w") ?? 0;
                var h = _mpv.GetPropertyDouble("osd-dimensions/h") ?? 0;
                var videoWidth = w - (_mpv.GetPropertyDouble("osd-dimensions/ml") ?? 0) - (_mpv.GetPropertyDouble("osd-dimensions/mr") ?? 0);
                var videoHeight = h - (_mpv.GetPropertyDouble("osd-dimensions/mt") ?? 0) - (_mpv.GetPropertyDouble("osd-dimensions/mb") ?? 0);
                if (videoWidth <= 1 || videoHeight <= 1)
                {
                    return;
                }
                var aspect = videoWidth / videoHeight;
                if (Math.Abs((aspect / Volatile.Read(ref _videoAspect)) - 1) > 0.005)
                {
                    Volatile.Write(ref _videoAspect, aspect);
                    _dispatcher.TryEnqueue(UpdateViewport);
                }
            }
            catch (ObjectDisposedException)
            {
            }
        });
    }

    #endregion

    /// <summary>Deletes the subtitle scripts that versions which showed danmaku through mpv left in the cache.</summary>
    private static void RemoveLegacyCache()
    {
        try
        {
            var directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BiliNative", "cache", "danmaku");
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

#if DEBUG
    #region Synthetic load

    /// <summary>
    /// Debug builds: with the environment variable BILINATIVE_DANMAKU_STRESS set to a number, every part shows
    /// that many generated danmaku per second instead of its own, over the whole height and stacked rather than
    /// dropped where they overlap, and the layer logs its timing.
    /// </summary>
    private static readonly int StressPerSecond =
        int.TryParse(Environment.GetEnvironmentVariable("BILINATIVE_DANMAKU_STRESS"), out var perSecond) ? Math.Clamp(perSecond, 0, 500) : 0;

    private static List<DanmakuItem> SyntheticDanmaku(double duration, int perSecond)
    {
        string[] phrases =
        [
            "前方高能", "哈哈哈哈哈哈", "这也太强了吧", "awsl", "2333333", "下次一定", "爷青回", "泪目", "火钳刘明", "好活当赏",
            "这个镜头我能看一百遍", "Bilibili 干杯 []~(￣▽￣)~*",
        ];
        int[] colors = [0xFFFFFF, 0xFFFFFF, 0xFFFFFF, 0xFFFFFF, 0xFE0302, 0xFFFF00, 0x00CD00, 0x4266BE, 0xCC0273, 0x000000];
        var random = new Random(20240601);
        var count = (int)(Math.Clamp(duration, 1, 4 * 3600) * perSecond);
        var items = new List<DanmakuItem>(count);
        for (var i = 0; i < count; i++)
        {
            var roll = random.Next(100);
            var text = phrases[random.Next(phrases.Length)];
            items.Add(new DanmakuItem
            {
                Id = i + 1,
                ProgressMilliseconds = (int)((long)i * 1000 / perSecond),
                Mode = roll < 86 ? DanmakuMode.Scroll : roll < 92 ? DanmakuMode.Top : roll < 98 ? DanmakuMode.Bottom : DanmakuMode.Reverse,
                FontSize = roll % 10 == 0 ? 18 : 25,
                Color = colors[random.Next(colors.Length)],
                // Every other text is unique and needs a drawing of its own.
                Content = i % 2 == 0 ? text : $"{text}{i}",
            });
        }
        return items;
    }

    #endregion
#endif

    private readonly record struct Stage(int Width, int Height)
    {
        /// <summary>Used until the video area has been laid out: a 16:9 video filling the default player area.</summary>
        public static readonly Stage Fallback = new((int)Math.Round(ReferenceStageHeight * 16 / 9), (int)ReferenceStageHeight);

        /// <summary>True when the difference is enough to misplace or mis-size the danmaku.</summary>
        public bool DiffersFrom(Stage other) =>
            Math.Abs(Height - other.Height) >= 2 ||
            Math.Abs(((double)Width / Height) - ((double)other.Width / other.Height)) > 0.005;
    }

    /// <summary>Fetch state of one part. Guarded by <see cref="Sync"/> unless noted.</summary>
    private sealed class PartState(long cid, long aid, int segmentCount)
    {
        public readonly Lock Sync = new();
        public readonly Dictionary<int, IReadOnlyList<DanmakuItem>> Segments = [];
        public readonly HashSet<int> InFlight = [];
        public readonly HashSet<int> Failed = [];

        /// <summary>Danmaku the account sent to this part from this window.</summary>
        public readonly List<DanmakuItem> Own = [];

        public long Cid { get; } = cid;

        public long Aid { get; } = aid;

        public int SegmentCount { get; private set; } = segmentCount;

        /// <summary>Workers of the current <see cref="Epoch"/>.</summary>
        public int Workers { get; set; }

        /// <summary>Bumped on cancellation so stale workers stop touching the state.</summary>
        public int Epoch { get; set; }

        /// <summary>UI thread: a layout has been requested for this part.</summary>
        public bool HasBuild { get; set; }

        public bool HasPendingSegments => NextSegment(1) >= 0;

        public bool GrowTo(int count)
        {
            lock (Sync)
            {
                if (count <= SegmentCount)
                {
                    return false;
                }
                SegmentCount = count;
                return true;
            }
        }

        /// <summary>The missing segment closest after the playhead, wrapping to earlier ones last; -1 when none.</summary>
        public int NextSegment(int current)
        {
            var best = -1;
            var bestScore = int.MaxValue;
            for (var i = 1; i <= SegmentCount; i++)
            {
                if (Segments.ContainsKey(i) || InFlight.Contains(i) || Failed.Contains(i))
                {
                    continue;
                }
                var score = i >= current ? i - current : SegmentCount + current - i;
                if (score < bestScore)
                {
                    (best, bestScore) = (i, score);
                }
            }
            return best;
        }
    }
}
