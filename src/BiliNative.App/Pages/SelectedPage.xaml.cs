using System.ComponentModel;
using BiliNative.App.Controls;
using BiliNative.App.Player;
using BiliNative.App.Services;
using BiliNative.Network;
using BiliNative.Network.Media;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Windows.Foundation;
using Windows.Graphics;
using SelectedFeedCursor = BiliNative.Network.Models.SelectedFeedCursor;
using VideoCard = BiliNative.Network.Models.VideoCard;

namespace BiliNative.App.Pages;

/// <summary>
/// 精选: a vertical stream of recommended videos, one at a time, played in the main window. The page starts playing
/// when it is entered and pauses when it is left. The previous or next entry slides in from the switch buttons, the
/// mouse wheel or the arrow keys; an entry that has played to its end moves on to the next. 「详情页」 continues the
/// video in the player window.
/// </summary>
/// <remarks>
/// The video is drawn on a native surface below the window's XAML layer, which shows through where nothing paints:
/// the main window clears its own background while this page is shown, and the page paints the background around
/// the play area. The surface cannot slide, so a switch slides the covers of the two entries over it.
/// </remarks>
public sealed partial class SelectedPage : Page
{
    /// <summary>The next page of the stream is requested once this few entries are left.</summary>
    private const int PrefetchRemaining = 3;

    /// <summary>Minimum time between two switches (the client debounces at 500 ms) and between two wheel steps.</summary>
    private const long SwitchIntervalMs = 500;
    private const long WheelIntervalMs = 300;

    private static readonly TimeSpan SlideDuration = TimeSpan.FromMilliseconds(300);

    // Play area inside the page: 12 from the sides and the bottom, 1 from the header, radius 4.
    private const double FrameSide = 12;
    private const double FrameTop = 1;
    private const double FrameRadius = 4;

    private const int CoverWidth = 1280;
    private const int CoverHeight = 720;
    private const int FaceSize = 80;

    private readonly SelectedFeedCursor _cursor = new();
    private readonly List<VideoCard> _items = [];
    private int _index = -1;
    private bool _feedLoading;
    private bool _playerFailed;

    private SelectedPlayback? _playback;

    /// <summary>The page is shown.</summary>
    private bool _active;

    /// <summary>The video was handed to the player window; it stays paused until it is played here again.</summary>
    private bool _handedOver;

    private bool _sliding;
    private long _lastSwitchAt = long.MinValue / 2;
    private long _lastWheelAt = long.MinValue / 2;
    private bool _surfaceSyncQueued;

    /// <summary>The cover in front, showing the current entry; the other one brings in the next entry.</summary>
    private Grid _frontCover;
    private Grid _backCover;

    public SelectedPage()
    {
        InitializeComponent();
        _frontCover = CoverA;
        _backCover = CoverB;

        Root.SizeChanged += (_, _) => UpdateSurround();
        PlayArea.SizeChanged += (_, _) => PlayAreaClip.Rect = new Rect(0, 0, PlayArea.ActualWidth, PlayArea.ActualHeight);
        VideoHost.LayoutUpdated += (_, _) => QueueSurfaceSync();
        Progress.SeekRequested += (_, seconds) => _playback?.ViewModel.SeekTo(seconds);
        VolumeSlider.ValueChanged += (_, value) => _playback?.ViewModel.SetVolume((int)Math.Round(value));
        AccountService.Changed += UpdateFollow;
        // The arrow keys and Space act on the page while it has the keyboard focus.
        Loaded += (_, _) =>
        {
            if (_active)
            {
                Focus(FocusState.Programmatic);
            }
        };
        UpdateSwitchButtons();
    }

    private VideoCard? Current => _index >= 0 && _index < _items.Count ? _items[_index] : null;

    private PlayerViewModel? ViewModel => _playback?.ViewModel;

    /// <summary>Playback may run: the page is shown and the video has not been handed to the player window.</summary>
    private bool CanPlay => _active && !_handedOver;

    /// <summary>The loaded details belong to the current entry.</summary>
    private bool HasCurrentDetail => ViewModel?.Detail is { } detail && Current is { } card && detail.Bvid == card.Bvid;

    #region Page lifetime

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _active = true;
        _handedOver = false;
        EnsurePlayback();
        if (_items.Count == 0)
        {
            _ = LoadFeedAsync();
        }
        else if (ViewModel is { } vm && vm.Request is not null)
        {
            vm.IsPlaying = true;
        }
        UpdateState();
        QueueSurfaceSync();
        Focus(FocusState.Programmatic);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _active = false;
        _playback?.Pause();
        DetailButton.Opacity = 0;
        VolumePopup.Visibility = Visibility.Collapsed;
    }

    private void EnsurePlayback()
    {
        if (_playback is not null || _playerFailed || App.MainWindow is not { } window)
        {
            return;
        }
        try
        {
            _playback = new SelectedPlayback(WinRT.Interop.WindowNative.GetWindowHandle(window), DispatcherQueue, PlayArea);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            AppLog.Write("selected", $"player failed to start: {ex.Message}");
            _playerFailed = true;
            return;
        }
        var vm = _playback.ViewModel;
        vm.PropertyChanged += OnViewModelChanged;
        vm.ToastRequested += text => BiliToast.Show(PlayArea, text);
        _playback.Ended += OnEnded;
        window.Closed += (_, _) => _playback.Dispose();
        UpdateVolume();
    }

    #endregion

    #region Stream

    private async Task LoadFeedAsync()
    {
        if (_feedLoading)
        {
            return;
        }
        _feedLoading = true;
        UpdateState();
        try
        {
            var page = await App.Bili.Home.GetSelectedAsync(_cursor);
            var known = _items.Select(i => i.Aid).ToHashSet();
            _items.AddRange(page.Items.Where(i => known.Add(i.Aid)));
        }
        catch (Exception ex) when (ex is BiliApiException or HttpRequestException or TaskCanceledException)
        {
            AppLog.Write("selected", $"stream page {_cursor.PageIndex} failed: {ex.Message}");
        }
        finally
        {
            _feedLoading = false;
        }

        if (_index < 0 && _items.Count > 0)
        {
            ShowFirst();
        }
        UpdateState();
        UpdateSwitchButtons();
    }

    private void ShowFirst()
    {
        _index = 0;
        var card = _items[0];
        SetCover(_frontCover, card);
        RefreshOverlay();
        _playback?.Open(card);
        PrefetchIfNeeded();
    }

    private void PrefetchIfNeeded()
    {
        if (_items.Count - 1 - _index < PrefetchRemaining)
        {
            _ = LoadFeedAsync();
        }
    }

    /// <summary>Moves to the previous (-1) or next (+1) entry.</summary>
    private void Move(int direction)
    {
        if (_sliding || _playback is null || Current is null)
        {
            return;
        }
        var target = _index + direction;
        if (target < 0)
        {
            return;
        }
        if (target >= _items.Count)
        {
            // The next entry is not loaded yet: its page is requested, and the next switch can move on to it.
            _ = LoadFeedAsync();
            return;
        }
        var now = Environment.TickCount64;
        if (now - _lastSwitchAt < SwitchIntervalMs)
        {
            return;
        }
        _lastSwitchAt = now;
        _ = SlideAsync(target, direction);
    }

    private async Task SlideAsync(int target, int direction)
    {
        _sliding = true;
        var coming = _items[target];
        var height = PlayArea.ActualHeight;
        _index = target;
        _handedOver = false;

        // The leaving entry's cover takes the place of its picture, which stops when the coming entry loads.
        _frontCover.Visibility = Visibility.Visible;
        SetCover(_backCover, coming);
        Translate(_backCover).Y = direction * height;
        _backCover.Visibility = Visibility.Visible;
        CenterPlayIcon.Visibility = Visibility.Collapsed;
        BufferingRing.IsActive = false;
        _playback!.Open(coming);
        if (!CanPlay)
        {
            _playback.Pause();
        }
        UpdateSwitchButtons();
        PrefetchIfNeeded();

        await AnimateAsync(
            (Translate(_frontCover), -direction * height),
            (Translate(_backCover), 0),
            (ItemOverlayTranslate, -direction * height));

        (_frontCover, _backCover) = (_backCover, _frontCover);
        _backCover.Visibility = Visibility.Collapsed;
        Translate(_backCover).Y = 0;
        ItemOverlayTranslate.Y = 0;
        _sliding = false;
        RefreshOverlay();
    }

    private static TranslateTransform Translate(UIElement element) => (TranslateTransform)element.RenderTransform;

    private static Task AnimateAsync(params (TranslateTransform Target, double To)[] moves)
    {
        var board = new Storyboard();
        var easing = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        foreach (var (target, to) in moves)
        {
            var animation = new DoubleAnimation { To = to, Duration = SlideDuration, EasingFunction = easing };
            Storyboard.SetTarget(animation, target);
            Storyboard.SetTargetProperty(animation, "Y");
            board.Children.Add(animation);
        }
        var done = new TaskCompletionSource();
        board.Completed += (_, _) =>
        {
            // The animated values hold until the storyboard stops; the final ones are set as plain values.
            board.Stop();
            foreach (var (target, to) in moves)
            {
                target.Y = to;
            }
            done.TrySetResult();
        };
        board.Begin();
        return done.Task;
    }

    private void OnEnded()
    {
        if (_active && !_sliding && ViewModel is { IsVideoReady: true })
        {
            Move(1);
        }
    }

    #endregion

    #region View model

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        var vm = ViewModel!;
        switch (e.PropertyName)
        {
            case nameof(PlayerViewModel.IsPlaying):
                if (vm.IsPlaying && !CanPlay)
                {
                    // A load that completes after the page was left, or after the hand-over, does not start playing.
                    _playback!.Pause();
                    return;
                }
                UpdatePlayState();
                break;
            case nameof(PlayerViewModel.Position):
            case nameof(PlayerViewModel.Duration):
            case nameof(PlayerViewModel.Buffered):
                if (!_sliding)
                {
                    UpdateProgress();
                }
                break;
            case nameof(PlayerViewModel.IsVideoReady):
                UpdateCover();
                UpdatePlayState();
                break;
            case nameof(PlayerViewModel.IsBuffering):
                BufferingRing.IsActive = vm.IsBuffering && !_sliding;
                break;
            case nameof(PlayerViewModel.IsLiked):
            case nameof(PlayerViewModel.LikeCount):
                UpdateLike();
                break;
            case nameof(PlayerViewModel.Detail):
            case nameof(PlayerViewModel.OwnerFans):
            case nameof(PlayerViewModel.IsFollowing):
                if (!_sliding)
                {
                    UpdateOwner();
                    UpdateFollow();
                    UpdateLike();
                }
                break;
            case nameof(PlayerViewModel.Volume):
            case nameof(PlayerViewModel.IsMuted):
                UpdateVolume();
                break;
        }
    }

    #endregion

    #region Overlay

    /// <summary>Shows the current entry in the overlay.</summary>
    private void RefreshOverlay()
    {
        UpdateOwner();
        UpdateFollow();
        UpdateLike();
        UpdateProgress();
        UpdatePlayState();
        UpdateCover();
        BufferingRing.IsActive = ViewModel?.IsBuffering == true;
    }

    private void UpdateOwner()
    {
        if (Current is not { } card)
        {
            return;
        }
        TitleText.Text = card.Title;
        OwnerName.Text = card.Owner.Name;
        OwnerFace.Fill = string.IsNullOrEmpty(card.Owner.FaceUrl)
            ? null
            : new ImageBrush
            {
                ImageSource = new BitmapImage(new Uri(BiliImageUrl.Resize(card.Owner.FaceUrl, FaceSize, FaceSize, BiliImageFormat.Jpeg)))
                {
                    DecodePixelWidth = FaceSize / 2,
                    DecodePixelType = DecodePixelType.Logical,
                },
                Stretch = Stretch.UniformToFill,
            };
        OwnerStats.Text = HasCurrentDetail
            ? $"{PlayerFormat.Count(ViewModel!.OwnerFans)}粉丝 · {PlayerFormat.Count(ViewModel.Detail!.Owner.Likes)}点赞"
            : string.Empty;
    }

    private void UpdateFollow()
    {
        var own = AccountService.Profile?.Mid is { } mid && Current?.Owner.Mid == mid;
        var followed = ViewModel?.IsFollowing == true || Current?.IsFollowed == true;
        FollowButton.Visibility = HasCurrentDetail && !own && !followed ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateLike()
    {
        if (Current is not { } card)
        {
            return;
        }
        var ready = HasCurrentDetail;
        LikeButton.IsEnabled = ready;
        LikeCount.Text = PlayerFormat.Count(ready ? ViewModel!.LikeCount : card.Stat.Like);
        LikeIcon.Foreground = ready && ViewModel!.IsLiked
            ? (Brush)Resources["SelectedLikedBrush"]
            : (Brush)Resources["SelectedOverlayTextBrush"];
    }

    private void UpdateProgress()
    {
        var vm = ViewModel;
        var duration = vm?.Duration is > 0 and var d ? d : Current?.DurationSeconds ?? 0;
        var position = vm?.IsVideoReady == true ? vm.Position : 0;
        Progress.Update(position, duration, vm?.Buffered ?? 0);
        TimeText.Text = $"{PlayerFormat.Time(position)} / {PlayerFormat.Time(duration)}";
    }

    private void UpdatePlayState()
    {
        var vm = ViewModel;
        var playing = vm?.IsPlaying == true;
        PlayIcon.Glyph = playing ? "PlayerPause" : "PlayerPlay";
        CenterPlayIcon.Visibility = !playing && vm?.IsVideoReady == true && !_sliding ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The front cover shows while switching and until the current entry's first frame.</summary>
    private void UpdateCover()
    {
        var show = Current is not null && (_sliding || ViewModel?.IsVideoReady != true);
        _frontCover.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateVolume()
    {
        if (ViewModel is not { } vm)
        {
            return;
        }
        var muted = vm.IsMuted || vm.Volume == 0;
        VolumeIcon.Glyph = muted ? "PlayerVolumeMuted" : "PlayerVolume";
        VolumeSlider.Value = muted ? 0 : vm.Volume;
    }

    private static void SetCover(Grid cover, VideoCard card)
    {
        var image = (Image)cover.Children[0];
        image.Source = string.IsNullOrEmpty(card.CoverUrl)
            ? null
            : new BitmapImage(new Uri(BiliImageUrl.Resize(card.CoverUrl, CoverWidth, CoverHeight, BiliImageFormat.Jpeg)));
    }

    private void UpdateSwitchButtons()
    {
        var canGoBack = _index > 0;
        PreviousButton.IsEnabled = canGoBack;
        PreviousButton.Opacity = canGoBack ? 0.5 : 0.3;
        var canGoOn = Current is not null;
        NextButton.IsEnabled = canGoOn;
        NextButton.Opacity = canGoOn ? 0.5 : 0.3;
    }

    /// <summary>The stream's own states: its first page loading, nothing to play, or no player.</summary>
    private void UpdateState()
    {
        var empty = _items.Count == 0 || _playerFailed;
        StateLayer.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        var loading = empty && _feedLoading && !_playerFailed;
        StateRing.IsActive = loading;
        StateRing.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        StateError.Visibility = empty && !loading ? Visibility.Visible : Visibility.Collapsed;
        StateErrorText.Text = _playerFailed ? "播放器加载失败" : "哎呀！好像加载失败了>.<";
        StateRetryButton.Visibility = _playerFailed ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Paints the page background around the play area, whose rounded corners follow its border.</summary>
    private void UpdateSurround()
    {
        var width = Root.ActualWidth;
        var height = Root.ActualHeight;
        var hole = new Rect(FrameSide, FrameTop, Math.Max(0, width - 2 * FrameSide), Math.Max(0, height - FrameTop - FrameSide));
        var outer = new PathFigure { StartPoint = new Point(0, 0), IsClosed = true };
        outer.Segments.Add(new LineSegment { Point = new Point(width, 0) });
        outer.Segments.Add(new LineSegment { Point = new Point(width, height) });
        outer.Segments.Add(new LineSegment { Point = new Point(0, height) });

        var r = Math.Min(FrameRadius, Math.Min(hole.Width, hole.Height) / 2);
        var arc = new Size(r, r);
        var inner = new PathFigure { StartPoint = new Point(hole.Left + r, hole.Top), IsClosed = true };
        inner.Segments.Add(new LineSegment { Point = new Point(hole.Right - r, hole.Top) });
        inner.Segments.Add(new ArcSegment { Point = new Point(hole.Right, hole.Top + r), Size = arc, SweepDirection = SweepDirection.Clockwise });
        inner.Segments.Add(new LineSegment { Point = new Point(hole.Right, hole.Bottom - r) });
        inner.Segments.Add(new ArcSegment { Point = new Point(hole.Right - r, hole.Bottom), Size = arc, SweepDirection = SweepDirection.Clockwise });
        inner.Segments.Add(new LineSegment { Point = new Point(hole.Left + r, hole.Bottom) });
        inner.Segments.Add(new ArcSegment { Point = new Point(hole.Left, hole.Bottom - r), Size = arc, SweepDirection = SweepDirection.Clockwise });
        inner.Segments.Add(new LineSegment { Point = new Point(hole.Left, hole.Top + r) });
        inner.Segments.Add(new ArcSegment { Point = new Point(hole.Left + r, hole.Top), Size = arc, SweepDirection = SweepDirection.Clockwise });

        var geometry = new PathGeometry { FillRule = FillRule.EvenOdd };
        geometry.Figures.Add(outer);
        geometry.Figures.Add(inner);
        Surround.Data = geometry;
    }

    #endregion

    #region Video surface

    /// <summary>
    /// Follows the layout with the surface once the framework has finished the pass it is in: moving the surface
    /// waits on mpv's window thread, which must not happen inside a layout pass (see PlayerWindow).
    /// </summary>
    private void QueueSurfaceSync()
    {
        if (_surfaceSyncQueued || _playback is null)
        {
            return;
        }
        _surfaceSyncQueued = true;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.High, () =>
        {
            _surfaceSyncQueued = false;
            SyncSurface();
        });
    }

    private void SyncSurface()
    {
        if (!_active || _playback is null || VideoHost.XamlRoot is not { } root || VideoHost.ActualWidth <= 0)
        {
            return;
        }
        var scale = root.RasterizationScale;
        var bounds = VideoHost.TransformToVisual(null).TransformBounds(
            new Rect(0, 0, VideoHost.ActualWidth, VideoHost.ActualHeight));
        _playback.Place(new RectInt32(
            (int)Math.Round(bounds.X * scale),
            (int)Math.Round(bounds.Y * scale),
            (int)Math.Round(bounds.Width * scale),
            (int)Math.Round(bounds.Height * scale)));
    }

    #endregion

    #region Input

    private void TogglePlay()
    {
        if (ViewModel is not { Request: not null } vm || _sliding)
        {
            return;
        }
        _handedOver = false;
        vm.TogglePlay();
    }

    private void OnVideoTapped(object sender, TappedRoutedEventArgs e)
    {
        Focus(FocusState.Programmatic);
        TogglePlay();
    }

    private void OnPlayClick(object sender, RoutedEventArgs e) => TogglePlay();

    private void OnPreviousClick(object sender, RoutedEventArgs e) => Move(-1);

    private void OnNextClick(object sender, RoutedEventArgs e) => Move(1);

    private void OnPlayAreaPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
        var delta = e.GetCurrentPoint(PlayArea).Properties.MouseWheelDelta;
        var now = Environment.TickCount64;
        if (delta == 0 || now - _lastWheelAt < WheelIntervalMs)
        {
            return;
        }
        _lastWheelAt = now;
        Move(delta < 0 ? 1 : -1);
    }

    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.Key)
        {
            case Windows.System.VirtualKey.Up:
            case Windows.System.VirtualKey.Down:
                // A held key switches once, as in the client.
                if (!e.KeyStatus.WasKeyDown)
                {
                    Move(e.Key == Windows.System.VirtualKey.Down ? 1 : -1);
                }
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.Space:
                if (!e.KeyStatus.WasKeyDown)
                {
                    TogglePlay();
                }
                e.Handled = true;
                break;
        }
    }

    private void OnPlayAreaPointerEntered(object sender, PointerRoutedEventArgs e) => DetailButton.Opacity = 1;

    private void OnPlayAreaPointerExited(object sender, PointerRoutedEventArgs e) => DetailButton.Opacity = 0;

    /// <summary>Continues the current video in the player window from where it is, and pauses it here.</summary>
    private void OnDetailClick(object sender, RoutedEventArgs e)
    {
        if (Current is not { } card || _playback is null)
        {
            return;
        }
        var vm = _playback.ViewModel;
        var start = vm.IsVideoReady ? vm.Position : 0;
        _handedOver = true;
        _playback.Pause();
        PlayerWindowManager.Open(new PlayerLaunchRequest(card.Bvid, vm.CurrentCid > 0 ? vm.CurrentCid : card.Cid, card.Title, card.CoverUrl)
        {
            StartSeconds = start,
        });
    }

    private void OnFollowClick(object sender, RoutedEventArgs e) => _ = _playback?.Actions.SetFollowingAsync(true);

    private void OnLikeClick(object sender, RoutedEventArgs e) => _ = _playback?.Actions.ToggleLikeAsync();

    private void OnVolumeClick(object sender, RoutedEventArgs e) => ViewModel?.ToggleMute();

    private DispatcherQueueTimer? _volumeHideTimer;

    private void OnVolumePointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _volumeHideTimer?.Stop();
        VolumePopup.Visibility = Visibility.Visible;
    }

    /// <summary>The slider hides a moment after the pointer left, so it can move between the button and the slider.</summary>
    private void OnVolumePointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_volumeHideTimer is null)
        {
            _volumeHideTimer = DispatcherQueue.CreateTimer();
            _volumeHideTimer.Interval = TimeSpan.FromMilliseconds(200);
            _volumeHideTimer.IsRepeating = false;
            _volumeHideTimer.Tick += (_, _) => VolumePopup.Visibility = Visibility.Collapsed;
        }
        _volumeHideTimer.Start();
    }

    private void OnRetryClick(object sender, RoutedEventArgs e) => _ = LoadFeedAsync();

    #endregion
}
