using System.ComponentModel;
using BiliNative.App.Controls;
using BiliNative.App.Models;
using BiliNative.App.Navigation;
using BiliNative.App.Pages;
using BiliNative.App.Services;
using BiliNative.Download;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Graphics;
using Windows.System;
using Windows.UI.Core;
using FavoriteChange = BiliNative.App.Player.Controls.FavoriteChange;

namespace BiliNative.App.Player;

/// <summary>
/// The persistent player window (player.html). Created hidden at startup, reused for every video,
/// hidden instead of destroyed when closed.
/// </summary>
public sealed partial class PlayerWindow : Window
{
    private const int DefaultWidth = 1088;
    private const int DefaultHeight = 662;
    private const int MiniWidth = 600;
    private const int MiniHeight = 360;
    private const int MinWidth = 320;
    private const int MinHeight = 180;
    private const double PanelWidth = 380;
    private static readonly TimeSpan DownloadToastDuration = TimeSpan.FromMilliseconds(1200);

    private readonly OverlappedPresenter _presenter;
    private readonly nint _hwnd;
    private bool _allowClose;
    private bool _hasBeenShown;
    private RectInt32 _boundsBeforeMini;
    private bool _maximizedBeforeMini;
    private bool _panelOpenBeforeFullScreen;
    private bool _miniLayout;
    private bool _largeLayout;
    private bool _pointerInWrap;
    private PlayerTheme _theme = AppSettings.Current.PlayerTheme switch
    {
        "dark" => PlayerTheme.Dark,
        "light" => PlayerTheme.Light,
        _ => PlayerTheme.FollowMain,
    };
    private FrameworkElement? _followedMainRoot;
    private bool _rightKeyHeld;
    private double _speedBeforeHold;

    public PlayerWindow(PlayerViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        ApplyTheme();
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _presenter = AppWindow.Presenter as OverlappedPresenter ?? OverlappedPresenter.Create();
        ConfigureWindow();

        Controls.Initialize(viewModel);
        RightPanel.Initialize(viewModel);
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _actions = new PlayerActions(viewModel, RootGrid);
        _progress = new WatchProgressReporter(viewModel, DispatcherQueue);

        Controls.FullScreenToggleRequested += (_, _) => ToggleFullScreen();
        ModalLayer.Changed += (root, opened) =>
        {
            if (root.Equals(RootGrid.XamlRoot))
            {
                _modalPopups = Math.Max(0, _modalPopups + (opened ? 1 : -1));
                UpdateDragRegions();
            }
        };
        Controls.FocusReturnRequested += (_, _) => FocusRoot.Focus(FocusState.Programmatic);
        RightPanel.DownloadRequested += (_, _) => ShowOfflineDialog();
        RightPanel.RelatedVideoRequested += (_, video) => ViewModel.Open(new PlayerLaunchRequest(video.Bvid, video.Cid, video.Title, video.Cover));
        Controls.DanmakuSender = _actions.SendDanmakuAsync;
        RightPanel.LikeRequested += (_, _) => _ = _actions.ToggleLikeAsync();
        RightPanel.TripleRequested += (_, _) => _ = _actions.TripleAsync();
        RightPanel.CoinRequested += (_, _) => _ = OpenCoinDialogAsync();
        RightPanel.FavoriteRequested += (_, _) => _ = OpenFavoriteDialogAsync();
        RightPanel.ShareRequested += (_, _) => OpenShareDialog();
        RightPanel.FollowRequested += (_, follow) => _ = _actions.SetFollowingAsync(follow);
        RightPanel.PicturePreviewRequested += ShowLightbox;
        RightPanel.FocusReturnRequested += (_, _) => FocusRoot.Focus(FocusState.Programmatic);
        Lightbox.Closed += (_, _) =>
        {
            UpdateDragRegions();
            FocusRoot.Focus(FocusState.Programmatic);
        };
        CoinPanel.CloseRequested += (_, _) => CloseDialogs();
        CoinPanel.Confirmed += (_, choice) => _ = ConfirmCoinsAsync(choice.Count, choice.AlsoLike);
        FavoritePanel.CloseRequested += (_, _) => CloseDialogs();
        FavoritePanel.SaveRequested += (_, change) => _ = SaveFavoritesAsync(change);
        SharePanel.CloseRequested += (_, _) => CloseDialogs();
        SharePanel.Completed += (_, message) =>
        {
            CloseDialogs();
            if (message is not null)
            {
                Controls.ShowToast(message);
            }
        };
        OfflineDialog.CloseRequested += (_, _) => CloseDialogs();
        OfflineDialog.MyDownloadsRequested += (_, _) => OpenMyDownloads();
        OfflineDialog.DownloadConfirmed += (_, selection) =>
        {
            var detail = ViewModel.Detail;
            CloseDialogs();
            if (detail is not null)
            {
                _ = StartDownloadsAsync(detail, selection);
            }
        };

        RootGrid.SizeChanged += (_, _) => UpdateLayoutMode();
        VideoArea.SizeChanged += (_, _) => Controls.ApplyLayout(_miniLayout, VideoArea.ActualWidth);
        RootGrid.Loaded += (_, _) => UpdateDragRegions();
        Header.SizeChanged += (_, _) => UpdateDragRegions();
        MiniDragBar.SizeChanged += (_, _) => UpdateDragRegions();
        FocusRoot.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnKeyDown), true);
        FocusRoot.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler(OnKeyUp), true);
        VideoArea.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => FocusRoot.Focus(FocusState.Programmatic)), true);
        _keyboard = new WindowKeyboardFocus(this, FocusRoot);

        SyncTitle();
        UpdateLayoutMode();

        // Video renders into a native surface below the XAML layer; the video region of the XAML tree
        // stays transparent (but hit-testable) so the picture shows through under the controls.
        SystemBackdrop = new TransparentBackdrop();
        PlayerNativeMethods.EraseWithBlack(_hwnd);
        _surface = new VideoSurface(_hwnd);
        if (!PlayerNativeMethods.KeepContentAboveSiblings(_hwnd))
        {
            AppLog.Write("player", "the XAML layer was not found among the child windows");
        }
        VideoHost.LayoutUpdated += (_, _) => SyncSurfaceBoundsAfterLayout();
        RootGrid.Background = null;
        VideoArea.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        VideoHost.Background = null;
        _mpv = BiliNative.Player.MpvPlayer.Create(_surface.Handle, Tuning.PlaybackTuning.Options());
        _tuning = Tuning.PlaybackTuning.Attach(_mpv);
        _superResolution = new Tuning.SuperResolution(_mpv);
        _superResolution.Switching += on => DispatcherQueue.TryEnqueue(() => viewModel.IsSwitchingSuperResolution = on);
        _superResolution.Failed += failure => DispatcherQueue.TryEnqueue(() => OnSuperResolutionFailed(failure));
        _frameInterpolation = new Tuning.FrameInterpolation(_mpv);
        _frameInterpolation.Switching += on => DispatcherQueue.TryEnqueue(() => viewModel.IsSwitchingFrameInterpolation = on);
        _frameInterpolation.Failed += failure => DispatcherQueue.TryEnqueue(() => OnFrameInterpolationFailed(failure));
        _frameInterpolation.SourceChanged += (fps, eligible) => DispatcherQueue.TryEnqueue(() =>
        {
            viewModel.FrameInterpolationSourceFps = fps;
            viewModel.IsFrameInterpolationEligible = eligible;
        });
        _pictureWatch = DispatcherQueue.CreateTimer();
        _pictureWatch.Interval = TimeSpan.FromSeconds(1);
        _pictureWatch.Tick += (_, _) => WatchPicture();
        Tuning.PlaybackTuning.Changed += OnTuningChanged;
        _rateMeter = new PlaybackRateMeter(_mpv);
        VideoInfo.Attach(_mpv, _rateMeter);
        VideoInfo.CloseRequested += () => SetVideoInfoWanted(false);
        VideoArea.AddHandler(UIElement.RightTappedEvent, new RightTappedEventHandler(OnVideoAreaRightTapped), true);
        _playback = new PlaybackController(viewModel, _mpv, App.Bili, App.Cdn, DispatcherQueue, _surface);
        _danmaku = new DanmakuController(viewModel, _mpv, App.Bili, DispatcherQueue, AppWindow, DanmakuHost, VideoHost);
        _thumbnailButtons = new TaskbarThumbnailButtons(_hwnd, viewModel);
        _subtitles = new Subtitles.SubtitleController(viewModel, SubtitleOverlay, Controls.SubtitleMenu, DispatcherQueue, App.Bili.Options.UserAgent);
        _playback.PlayUrlLoaded += _subtitles.OnStreamsLoaded;
        SubtitleOverlay.ControlsVisible = Controls.AreControlsVisible;
        Controls.ControlsVisibilityChanged += (_, visible) => SubtitleOverlay.ControlsVisible = visible;
        _mpv.VideoReconfigured += OnVideoShapeMayHaveChanged;
        _mpv.PlaybackRestarted += OnVideoShapeMayHaveChanged;
        Closed += (_, _) =>
        {
            Tuning.PlaybackTuning.Changed -= OnTuningChanged;
            _thumbnailButtons.Dispose();
            _fullScreenTransition?.Overlay.Dispose();
            ReleaseWindowedImage();
            _subtitles.Dispose();
            _playback.Dispose();
            VideoInfo.IsShown = false;
            _rateMeter.Dispose();
            _superResolution.Dispose();
            _frameInterpolation.Dispose();
            _tuning.Dispose();
            _mpv.Dispose();
            _surface.Dispose();
        };
    }

    private readonly VideoSurface _surface;
    private readonly BiliNative.Player.MpvPlayer _mpv;
    private readonly IDisposable _tuning;
    private readonly Tuning.SuperResolution _superResolution;
    private readonly Tuning.FrameInterpolation _frameInterpolation;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _pictureWatch;
    private readonly PlaybackRateMeter _rateMeter;
    private bool _isShown;
    private int _coveredChecks;
    private bool _videoInfoWanted;
    private readonly PlaybackController _playback;
    private readonly DanmakuController _danmaku;
    private readonly TaskbarThumbnailButtons _thumbnailButtons;
    private readonly Subtitles.SubtitleController _subtitles;
    private readonly PlayerActions _actions;
    private readonly WatchProgressReporter _progress;

    /// <summary>
    /// Follows the layout with the surface once the framework has finished the pass it is in. Moving the surface
    /// has mpv, which watches it from this thread, wait for its own window on another thread, and this thread
    /// runs what other threads have queued for it while it waits. The framework ends the process when that
    /// happens inside a layout pass or a rendering callback.
    /// </summary>
    private void SyncSurfaceBoundsAfterLayout()
    {
        if (_surfaceSyncQueued)
        {
            return;
        }
        _surfaceSyncQueued = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.High, () =>
        {
            _surfaceSyncQueued = false;
            SyncSurfaceBounds();
        });
    }

    private bool _surfaceSyncQueued;

    private void SyncSurfaceBounds()
    {
        KeepSurfaceBelowContent();
        // A fullscreen transition places the surface itself.
        if (_surfaceHeld || VideoHost.XamlRoot is null || VideoHost.ActualWidth <= 0)
        {
            return;
        }
        var scale = VideoHost.XamlRoot.RasterizationScale;
        var bounds = VideoHost.TransformToVisual(null).TransformBounds(
            new Windows.Foundation.Rect(0, 0, VideoHost.ActualWidth, VideoHost.ActualHeight));
        var area = new RectInt32(
            (int)Math.Round(bounds.X * scale),
            (int)Math.Round(bounds.Y * scale),
            (int)Math.Round(bounds.Width * scale),
            (int)Math.Round(bounds.Height * scale));
        // Fullscreen, the video has the whole window. The layout, in whole units of its own, can come out a
        // pixel short of it, which would put the picture a pixel off the middle of the screen.
        if (ViewModel.IsFullScreen && PlayerNativeMethods.GetClientRect(_hwnd, out var client)
            && Math.Abs(area.X) <= 2 && Math.Abs(area.Y) <= 2
            && Math.Abs(area.Width - client.Right) <= 2 && Math.Abs(area.Height - client.Bottom) <= 2)
        {
            area = new RectInt32(0, 0, client.Right, client.Bottom);
        }
        PlaceVideo(area);
    }

    /// <summary>
    /// Gives the video <paramref name="area"/> (client pixels): the picture is as large as fits in it, centred.
    /// The surface mpv draws on is not the area but a rectangle of the display's shape around the picture
    /// (<see cref="SurfaceFor"/>), so the surface has one shape at every size, the whole display included. mpv
    /// takes a new size some display frames after the surface has it, and the compositor stretches the last
    /// picture over the surface meanwhile: between two sizes of one shape that only scales the picture, where it
    /// would otherwise squeeze it.
    /// </summary>
    private void PlaceVideo(RectInt32 area)
    {
        var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).OuterBounds;
        _surface.SetBounds(SurfaceFor(area, _videoSize, new SizeInt32(display.Width, display.Height)));
        if (area != _videoArea)
        {
            _videoArea = area;
            VideoBoundsChanged?.Invoke(area);
            HoldDanmakuOnPicture();
        }
    }

    /// <summary>Size of the picture as it is displayed, in its own pixels; null while there is none.</summary>
    private SizeInt32? _videoSize;

    private SizeInt32? ReadVideoSize()
    {
        if (_mpv.GetPropertyDouble("video-out-params/dw") is not { } width || width < 1
            || _mpv.GetPropertyDouble("video-out-params/dh") is not { } height || height < 1)
        {
            return null;
        }
        var rotated = _mpv.GetPropertyDouble("video-out-params/rotate") is { } rotate && (int)rotate % 180 == 90;
        return rotated ? new SizeInt32((int)height, (int)width) : new SizeInt32((int)width, (int)height);
    }

    /// <summary>Called on mpv's event thread.</summary>
    private void OnVideoShapeMayHaveChanged()
    {
        SizeInt32? size;
        try
        {
            size = ReadVideoSize();
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        DispatcherQueue.TryEnqueue(() =>
        {
            if (size == _videoSize)
            {
                return;
            }
            _videoSize = size;
            SubtitleOverlay.VideoSize = size;
            if (!_surfaceHeld)
            {
                SyncSurfaceBounds();
            }
        });
    }

    /// <summary>The size mpv gives a picture of <paramref name="video"/> on a surface of the given size.</summary>
    private static SizeInt32 FitLikeMpv(int width, int height, SizeInt32 video)
    {
        var fitWidth = width;
        var fitHeight = (int)((float)width / video.Width * video.Height);
        if (fitHeight > height)
        {
            fitHeight = height;
            fitWidth = Math.Min(width, (int)((float)height / video.Height * video.Width));
        }
        return new SizeInt32(Math.Max(1, fitWidth), Math.Max(1, fitHeight));
    }

    /// <summary>Where mpv shows the picture on a surface at <paramref name="surface"/>: as large as fits, centred.</summary>
    private static RectInt32 PictureIn(RectInt32 surface, SizeInt32? video)
    {
        if (video is not { Width: > 0, Height: > 0 } size || surface.Width <= 1 || surface.Height <= 1)
        {
            return surface;
        }
        var fit = FitLikeMpv(surface.Width, surface.Height, size);
        return new RectInt32(
            surface.X + (surface.Width - fit.Width) / 2, surface.Y + (surface.Height - fit.Height) / 2, fit.Width, fit.Height);
    }

    /// <summary>
    /// The surface for a video area: the smallest rectangle of the display's shape around the picture as it fits
    /// in the area. It can reach beyond the area, under what the window draws around the video, with nothing of
    /// the picture there.
    /// </summary>
    private static RectInt32 SurfaceFor(RectInt32 area, SizeInt32? video, SizeInt32 display)
    {
        if (video is not { Width: > 0, Height: > 0 } || display.Width <= 0 || display.Height <= 0
            || area.Width <= 1 || area.Height <= 1)
        {
            return area;
        }
        var picture = PictureIn(area, video);
        int width, height;
        if ((long)picture.Width * display.Height >= (long)picture.Height * display.Width)
        {
            width = picture.Width;
            height = Math.Max(picture.Height, (int)Math.Round((double)width * display.Height / display.Width));
        }
        else
        {
            height = picture.Height;
            width = Math.Max(picture.Width, (int)Math.Round((double)height * display.Width / display.Height));
        }
        return new RectInt32(
            picture.X - (width - picture.Width) / 2, picture.Y - (height - picture.Height) / 2, width, height);
    }

    /// <summary>
    /// During a fullscreen transition the danmaku stay on the picture where the surface shows it, whatever the
    /// layout has become meanwhile: the transition shows that part of the window scaled, danmaku included.
    /// </summary>
    private void HoldDanmakuOnPicture()
    {
        if (_fullScreenTransition is not null)
        {
            HoldDanmakuAt(PictureIn(_videoArea, _videoSize));
        }
    }

    /// <summary>Puts the danmaku on <paramref name="picture"/>, in pixels of the client area, until a transition ends.</summary>
    private void HoldDanmakuAt(RectInt32 picture)
    {
        if (RootGrid.XamlRoot is not { } root)
        {
            return;
        }
        var scale = root.RasterizationScale;
        _danmaku.SetViewport(new Windows.Foundation.Rect(
            picture.X / scale, picture.Y / scale, picture.Width / scale, picture.Height / scale));
    }

    /// <summary>
    /// The area the video has in the window, in pixels of the client area. During a fullscreen transition it is
    /// where the video stays in the window while the transition shows that area magnified, which can differ from
    /// the XAML layout for a few frames; anything drawn over the video should follow this rather than the layout.
    /// </summary>
    public RectInt32 VideoBounds => _videoArea;

    public event Action<RectInt32>? VideoBoundsChanged;

    private RectInt32 _videoArea;

    /// <summary>
    /// Everything drawn over the picture, the dialogs and their mask included, is XAML composited above the video
    /// surface, which therefore has to stay the lowest child window.
    /// </summary>
    private void KeepSurfaceBelowContent()
    {
        if (_surface.EnsureBottom() && _surfaceReorders++ < MaxLoggedSurfaceReorders)
        {
            AppLog.Write("player", "video surface was above another child window; order restored");
        }
    }

    private const int MaxLoggedSurfaceReorders = 20;
    private int _surfaceReorders;

    public PlayerViewModel ViewModel { get; }

    private double Scale => NativeMethods.GetDpiForWindow(_hwnd) / 96.0;

    private bool IsMaximized => _presenter.State == OverlappedPresenterState.Maximized;

    #region Window setup

    private void ConfigureWindow()
    {
        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Collapsed;
        AppWindow.SetIcon(App.IconPath);
        var scale = Scale;
        _presenter.PreferredMinimumWidth = (int)(MinWidth * scale);
        _presenter.PreferredMinimumHeight = (int)(MinHeight * scale);

        AppWindow.Closing += (_, args) =>
        {
            if (!_allowClose)
            {
                args.Cancel = true;
                HideWindow();
            }
        };
        AppWindow.Changed += (_, args) =>
        {
            if (args.DidPresenterChange || args.DidSizeChange)
            {
                UpdateMaximizeButton();
            }
            if (args.DidPositionChange || args.DidSizeChange)
            {
                UpdateDisplayLimit();
            }
        };
        Activated += (_, args) =>
        {
            var active = args.WindowActivationState != WindowActivationState.Deactivated;
            Controls.SetWindowActive(active);
            if (active)
            {
                Tuning.PlaybackTuning.RefreshDriverSettings();
            }
        };

        var nonClient = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        nonClient.PointerEntered += (_, _) => DispatcherQueue.TryEnqueue(() => SetPointerOverWindow(true));
        nonClient.PointerMoved += (_, args) => DispatcherQueue.TryEnqueue(() =>
        {
            if (_miniLayout)
            {
                Controls.OnPointerActivity(args.Point.Y / Scale);
            }
        });
        nonClient.PointerExited += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (!PlayerNativeMethods.IsCursorOver(_hwnd))
            {
                SetPointerOverWindow(false);
                Controls.OnPointerLeft();
            }
        });
    }

    private void PlaceDefault()
    {
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        ResizeClient(DefaultWidth, DefaultHeight);
        var size = AppWindow.Size;
        AppWindow.Move(new PointInt32(area.X + (area.Width - size.Width) / 2, area.Y + (area.Height - size.Height) / 2));
    }

    /// <summary>
    /// Sizes the window so the XAML content area is exactly <paramref name="width"/>×<paramref name="height"/> epx,
    /// clamped to the work area. AppWindow.ResizeClient would exclude the collapsed caption height.
    /// </summary>
    private void ResizeClient(double width, double height)
    {
        var scale = Scale;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        PlayerNativeMethods.GetClientRect(_hwnd, out var client);
        var size = AppWindow.Size;
        var frameX = size.Width - (client.Right - client.Left);
        var frameY = size.Height - (client.Bottom - client.Top);
        AppWindow.Resize(new SizeInt32(
            Math.Min((int)Math.Round(width * scale) + frameX, area.Width),
            Math.Min((int)Math.Round(height * scale) + frameY, area.Height)));
    }

    /// <summary>Current XAML content size in epx.</summary>
    private (double Width, double Height) ClientSizeEpx()
    {
        PlayerNativeMethods.GetClientRect(_hwnd, out var client);
        var scale = Scale;
        return ((client.Right - client.Left) / scale, (client.Bottom - client.Top) / scale);
    }

    /// <summary>Shows and activates the window; the first show places it at the default size, centred.</summary>
    public void ShowAndActivate()
    {
        if (!_hasBeenShown)
        {
            _hasBeenShown = true;
            PlaceDefault();
        }
        if (_presenter.State == OverlappedPresenterState.Minimized)
        {
            _presenter.Restore();
        }
        _isShown = true;
        UpdateDisplayLimit();
        SyncSuperResolution();
        SyncVideoInfo();
        AppWindow.Show();
        Activate();
        FocusRoot.Focus(FocusState.Programmatic);
        Controls.Flash(3000);
    }

    /// <summary>Close button / Alt+F4: leaves fullscreen and the mini window, stops playback and hides.</summary>
    private void HideWindow()
    {
        MoreFlyout.Hide();
        CloseDialogs();
        _fullScreenToggleQueued = false;
        EndFullScreenTransition(fadeChrome: false);
        if (ViewModel.IsFullScreen)
        {
            ToggleFullScreen(animate: false);
        }
        if (ViewModel.IsMiniMode)
        {
            ExitMini();
        }
        // A position sought while paused has not been reported yet.
        _progress.Report();
        ViewModel.OnWindowHidden();
        _isShown = false;
        SyncSuperResolution();
        SyncVideoInfo();
        AppWindow.Hide();
        BringMainWindowToFront();
    }

    /// <summary>
    /// Hands the target to the super resolution of the player, and the frame rate chosen to its frame
    /// interpolation, which rests while the window is hidden. While there is super resolution, the picture is
    /// watched: it rests while the window is hidden, minimized or covered, a game in front needs the adapter more.
    /// Kept running in the background, it rests only while the window is hidden.
    /// </summary>
    private void SyncSuperResolution()
    {
        _frameInterpolation.Choice = ViewModel.FrameRateChoice;
        _frameInterpolation.IsOnScreen = _isShown;
        _superResolution.Target = ViewModel.SuperResolutionTarget;
        VideoInfo.IsSuperResolutionAsked = ViewModel.SuperResolutionTarget != 0;
        _coveredChecks = 0;
        _superResolution.IsOnScreen = _isShown;
        if (_isShown && ViewModel.SuperResolutionTarget != 0 && !Tuning.PlaybackTuning.Settings.SuperResolutionInBackground)
        {
            _pictureWatch.Start();
        }
        else
        {
            _pictureWatch.Stop();
        }
    }

    /// <summary>Called on the thread that changed the settings.</summary>
    private void OnTuningChanged() => DispatcherQueue.TryEnqueue(SyncSuperResolution);

    /// <summary>A picture that has been out of sight for two looks in a row counts as covered; one in sight counts at once.</summary>
    private void WatchPicture()
    {
        if (PlayerNativeMethods.IsOnScreen(_surface.Handle))
        {
            _coveredChecks = 0;
            _superResolution.IsOnScreen = true;
        }
        else if (++_coveredChecks >= 2)
        {
            _superResolution.IsOnScreen = false;
        }
    }

    /// <summary>No resolution above that of the display the window is on is offered or used.</summary>
    private void UpdateDisplayLimit()
    {
        var bounds = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).OuterBounds;
        var shortSide = Math.Min(bounds.Width, bounds.Height);
        if (shortSide > 0)
        {
            ViewModel.DisplayShortSide = shortSide;
            _superResolution.DisplayLimit = shortSide;
            VideoInfo.DisplaySize = new SizeInt32(bounds.Width, bounds.Height);
        }
    }

    /// <summary>
    /// 视频信息 is shown while it is asked for, the window is open and the picture has room for it: the mini
    /// layout has not.
    /// </summary>
    private void SyncVideoInfo() => VideoInfo.IsShown = _videoInfoWanted && _isShown && !_miniLayout;

    private void SetVideoInfoWanted(bool wanted)
    {
        _videoInfoWanted = wanted;
        SyncVideoInfo();
    }

    private void OnVideoAreaRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (_miniLayout || IsDialogOpen || ViewModel.SpaceMid != 0 || ViewModel.Request is null)
        {
            return;
        }
        VideoInfoMenuCheck.Opacity = _videoInfoWanted ? 1 : 0;
        VideoMenu.ShowAt(VideoArea, new FlyoutShowOptions
        {
            Position = e.GetPosition(VideoArea),
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
        });
        e.Handled = true;
    }

    private void OnVideoInfoMenuClick(object sender, RoutedEventArgs e)
    {
        VideoMenu.Hide();
        SetVideoInfoWanted(!_videoInfoWanted);
    }

    private void OnSuperResolutionFailed(Tuning.SuperResolutionFailure failure)
    {
        if (ViewModel.SuperResolutionTarget == 0)
        {
            return;
        }
        ViewModel.DropSuperResolution();
        ViewModel.ShowToast(failure == Tuning.SuperResolutionFailure.Overloaded
            ? "显卡跟不上播放，已关闭超分"
            : "超分未能开启，请在 NVIDIA App 的「RTX 视频增强」中开启超分辨率");
    }

    /// <summary>
    /// Frame interpolation that falls behind steps down from 120 to 60 fps where the video is slower than that, and
    /// ends otherwise; one that cannot run ends.
    /// </summary>
    private void OnFrameInterpolationFailed(Tuning.FrameInterpolationFailure failure)
    {
        var choice = ViewModel.FrameRateChoice;
        if (choice == 0)
        {
            return;
        }
        if (failure == Tuning.FrameInterpolationFailure.Unavailable)
        {
            ViewModel.FrameRateChoice = 0;
            ViewModel.ShowToast("插帧未能开启，已关闭插帧");
        }
        else if (choice == 120 && 60 >= ViewModel.FrameInterpolationSourceFps * Tuning.FrameInterpolation.MinimumGain)
        {
            ViewModel.FrameRateChoice = 60;
            ViewModel.ShowToast("显卡跟不上播放，插帧已降到 60 帧");
        }
        else
        {
            ViewModel.FrameRateChoice = 0;
            ViewModel.ShowToast("显卡跟不上播放，已关闭插帧");
        }
    }

    /// <summary>Closes the window for real (application exit).</summary>
    public void CloseForReal()
    {
        _progress.Flush(TimeSpan.FromSeconds(2));
        _allowClose = true;
        Close();
    }

    #endregion

    #region View model

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerViewModel.Title):
                SyncTitle();
                break;
            case nameof(PlayerViewModel.SuperResolutionTarget):
            case nameof(PlayerViewModel.FrameRateChoice):
                SyncSuperResolution();
                break;
            case nameof(PlayerViewModel.Request):
                // The dialogs act on the video they were opened for.
                CloseDialogs();
                break;
            case nameof(PlayerViewModel.Cover):
                CoverImage.Source = ViewModel.Cover is { } cover ? PlayerImages.Cover(cover, 1280) : null;
                break;
            case nameof(PlayerViewModel.IsVideoReady):
                CoverImage.Visibility = ViewModel.IsVideoReady ? Visibility.Collapsed : Visibility.Visible;
                break;
            case nameof(PlayerViewModel.SpaceMid):
                SyncSpace();
                break;
            case nameof(PlayerViewModel.CanGoBack):
            case nameof(PlayerViewModel.CanGoForward):
                HistoryBackButton.Opacity = ViewModel.CanGoBack ? 1 : 0.5;
                HistoryForwardButton.Opacity = ViewModel.CanGoForward ? 1 : 0.5;
                break;
            case nameof(PlayerViewModel.IsPinned):
                _presenter.IsAlwaysOnTop = ViewModel.IsPinned;
                AnimatePin(ViewModel.IsPinned ? -45 : 0);
                BiliToolTip.SetText(PinButton, ViewModel.IsPinned ? "取消置顶" : "窗口置顶");
                BiliToolTip.SetText(MiniPinButton, ViewModel.IsPinned ? "取消置顶" : "窗口置顶");
                break;
            case nameof(PlayerViewModel.IsPanelOpen):
            case nameof(PlayerViewModel.IsMiniMode):
            case nameof(PlayerViewModel.IsFullScreen):
                UpdateLayoutMode();
                break;
            case nameof(PlayerViewModel.PanelTab):
                UpdatePanelToggle();
                break;
        }
    }

    /// <summary>The video that was playing when a space page covered it; it plays on when the page goes away.</summary>
    private PlayerLaunchRequest? _playingUnderSpace;

    /// <summary>
    /// Shows the space of a user in this window, as a history entry over the video, when the window is in front
    /// and in its regular layout; false leaves it to the main window.
    /// </summary>
    public bool TryOpenSpace(long mid)
    {
        if (!AppWindow.IsVisible || NativeMethods.GetForegroundWindow() != _hwnd || ViewModel.IsFullScreen || ViewModel.IsMiniMode ||
            ViewModel.Request is null)
        {
            return false;
        }
        ViewModel.OpenSpace(mid);
        return true;
    }

    /// <summary>Puts the space page over the player wrap, pausing the video, or takes it away again.</summary>
    private void SyncSpace()
    {
        var mid = ViewModel.SpaceMid;
        if (mid > 0)
        {
            if (SpaceLayer.Visibility != Visibility.Visible)
            {
                _playingUnderSpace = ViewModel.IsPlaying ? ViewModel.Request : null;
                ViewModel.IsPlaying = false;
                CloseDialogs();
                SpaceLayer.Visibility = Visibility.Visible;
            }
            SpaceFrame.Navigate(typeof(SpacePage), mid, new SuppressNavigationTransitionInfo());
            SpaceFrame.BackStack.Clear();
            return;
        }
        if (SpaceLayer.Visibility == Visibility.Visible)
        {
            SpaceLayer.Visibility = Visibility.Collapsed;
            SpaceFrame.Content = null;
            // Another video opened from the space page starts by itself.
            if (_playingUnderSpace is { } video && ReferenceEquals(video, ViewModel.Request))
            {
                ViewModel.IsPlaying = true;
            }
            _playingUnderSpace = null;
            FocusRoot.Focus(FocusState.Programmatic);
        }
    }

    private void SyncTitle()
    {
        Title = string.IsNullOrEmpty(ViewModel.Title) ? "BiliNative" : ViewModel.Title;
        MiniTitle.Text = ViewModel.Title;
        HistoryBackButton.Opacity = ViewModel.CanGoBack ? 1 : 0.5;
        HistoryForwardButton.Opacity = ViewModel.CanGoForward ? 1 : 0.5;
    }

    private void AnimatePin(double angle)
    {
        var storyboard = new Storyboard();
        foreach (var rotation in new[] { PinRotation, MiniPinRotation })
        {
            var animation = new DoubleAnimation { To = angle, Duration = TimeSpan.FromMilliseconds(200) };
            Storyboard.SetTarget(animation, rotation);
            Storyboard.SetTargetProperty(animation, "Angle");
            storyboard.Children.Add(animation);
        }
        storyboard.Begin();
    }

    #endregion

    #region Layout

    /// <summary>
    /// Applies the size classes: large (≥1040×560) may show the panel, mini (≤820 wide or ≤460 high, or 小窗)
    /// hides the title bar and uses the floating drag strip.
    /// </summary>
    private void UpdateLayoutMode()
    {
        var vm = ViewModel;
        var width = RootGrid.ActualWidth;
        var height = RootGrid.ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }
        var fullScreen = vm.IsFullScreen;
        _miniLayout = !fullScreen && (vm.IsMiniMode || width <= 820 || height <= 460);
        _largeLayout = width >= 1040 && height >= 560;

        var showHeader = !_miniLayout && !fullScreen;
        Header.Visibility = showHeader ? Visibility.Visible : Visibility.Collapsed;
        HeaderRow.Height = new GridLength(showHeader ? 48 : 0);
        // On the way into fullscreen the border is off already (see PrepareWindowChange), and stays off through the
        // layout changes made before the window counts as fullscreen: it would lie across the picture.
        var entering = _fullScreenTransition is { Exiting: false };
        RootGrid.BorderThickness = new Thickness(_miniLayout || fullScreen || entering ? 0 : 1);

        var showPanel = vm.IsPanelOpen && !_miniLayout && (_largeLayout || fullScreen);
        RightPanel.Visibility = showPanel ? Visibility.Visible : Visibility.Collapsed;
        PanelColumn.Width = new GridLength(showPanel && !fullScreen ? PanelWidth - 1 : 0);

        MiniDragBar.Visibility = _miniLayout ? Visibility.Visible : Visibility.Collapsed;
        MiniExitButton.Visibility = Visibility.Visible;
        BiliToolTip.SetText(MiniExitButton, vm.IsMiniMode ? "退出小窗" : "恢复窗口");
        if (_miniLayout)
        {
            MoreFlyout.Hide();
        }

        Controls.ApplyLayout(_miniLayout, VideoArea.ActualWidth);
        SyncVideoInfo();
        UpdatePanelToggle();
        UpdateDragRegions();
    }

    private void UpdatePanelToggle()
    {
        var showPanel = RightPanel.Visibility == Visibility.Visible;
        PanelToggle.Visibility = _pointerInWrap && !_miniLayout ? Visibility.Visible : Visibility.Collapsed;
        PanelToggle.Margin = new Thickness(0, 0, showPanel ? PanelWidth : 0, 0);
        PanelToggleRotation.Angle = showPanel ? 0 : 180;
        var intro = ViewModel.PanelTab == PlayerPanelTab.Intro;
        BiliToolTip.SetText(PanelToggle, (showPanel, intro) switch
        {
            (true, true) => "隐藏简介（X）",
            (false, true) => "显示简介（X）",
            (true, false) => "隐藏评论（C）",
            _ => "显示评论（C）",
        });
    }

    private void OnWrapPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _pointerInWrap = true;
        UpdatePanelToggle();
    }

    private void OnWrapPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _pointerInWrap = false;
        UpdatePanelToggle();
    }

    private void OnPanelTogglePointerEntered(object sender, PointerRoutedEventArgs e)
        => PanelToggle.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xCC, 0, 0, 0));

    private void OnPanelTogglePointerExited(object sender, PointerRoutedEventArgs e)
        => PanelToggle.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x80, 0, 0, 0));

    private void OnPanelToggleClick(object sender, RoutedEventArgs e) => TogglePanel();

    /// <summary>Shows or hides the panel; a window too small for it is stretched first.</summary>
    private void TogglePanel()
    {
        var visible = RightPanel.Visibility == Visibility.Visible;
        if (visible)
        {
            ViewModel.IsPanelOpen = false;
            return;
        }
        if (!_largeLayout && !ViewModel.IsFullScreen)
        {
            StretchWindow(1040, 560);
        }
        ViewModel.IsPanelOpen = true;
    }

    /// <summary>X / C: opens the panel on <paramref name="tab"/>, or hides it when that tab is already showing.</summary>
    private void TogglePanelTab(PlayerPanelTab tab)
    {
        if (RightPanel.Visibility == Visibility.Visible && ViewModel.PanelTab == tab)
        {
            ViewModel.IsPanelOpen = false;
            return;
        }
        ViewModel.PanelTab = tab;
        if (RightPanel.Visibility != Visibility.Visible)
        {
            TogglePanel();
        }
    }

    /// <summary>Grows the client area to at least the given size (epx), keeping the top-left corner on screen.</summary>
    private void StretchWindow(int minWidth, int minHeight)
    {
        if (ViewModel.IsMiniMode)
        {
            ExitMini();
        }
        if (IsMaximized)
        {
            return;
        }
        var client = ClientSizeEpx();
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        ResizeClient(Math.Max(client.Width, minWidth), Math.Max(client.Height, minHeight));
        var position = AppWindow.Position;
        var size = AppWindow.Size;
        AppWindow.Move(new PointInt32(
            Math.Clamp(position.X, area.X, Math.Max(area.X, area.X + area.Width - size.Width)),
            Math.Clamp(position.Y, area.Y, Math.Max(area.Y, area.Y + area.Height - size.Height))));
    }

    #endregion

    #region Window modes

    private void OnPinClick(object sender, RoutedEventArgs e) => ViewModel.IsPinned = !ViewModel.IsPinned;

    private void OnMiniClick(object sender, RoutedEventArgs e) => ToggleMini();

    private void OnMiniExitClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsMiniMode)
        {
            ExitMini();
        }
        else
        {
            StretchWindow(DefaultWidth, DefaultHeight);
        }
    }

    private void ToggleMini()
    {
        if (ViewModel.IsMiniMode)
        {
            ExitMini();
        }
        else
        {
            EnterMini();
        }
    }

    /// <summary>小窗: 600×360 client area centred on the current window centre, always on top.</summary>
    private void EnterMini()
    {
        if (ViewModel.IsMiniMode || ViewModel.IsFullScreen)
        {
            return;
        }
        var position = AppWindow.Position;
        var size = AppWindow.Size;
        var centerX = position.X + size.Width / 2;
        var centerY = position.Y + size.Height / 2;
        _maximizedBeforeMini = IsMaximized;
        if (_maximizedBeforeMini)
        {
            _presenter.Restore();
        }
        _boundsBeforeMini = new RectInt32(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);

        ResizeClient(MiniWidth, MiniHeight);
        var miniSize = AppWindow.Size;
        AppWindow.Move(new PointInt32(centerX - miniSize.Width / 2, centerY - miniSize.Height / 2));
        ViewModel.IsMiniMode = true;
        ViewModel.IsPinned = true;
    }

    /// <summary>Leaves 小窗: restores the exact previous bounds and clears always-on-top.</summary>
    private void ExitMini()
    {
        if (!ViewModel.IsMiniMode)
        {
            return;
        }
        ViewModel.IsMiniMode = false;
        AppWindow.MoveAndResize(_boundsBeforeMini);
        if (_maximizedBeforeMini)
        {
            _presenter.Maximize();
        }
        ViewModel.IsPinned = false;
    }

    /// <summary>
    /// Enters or leaves fullscreen. The video area grows from its place to fill the screen and shrinks back to
    /// it; a toggle asked for during the transition runs when it has ended.
    /// </summary>
    /// <param name="animate">False switches at once, as does the system setting that turns animations off.</param>
    private void ToggleFullScreen(bool animate = true)
    {
        if (_fullScreenTransition is not null)
        {
            _fullScreenToggleQueued = !_fullScreenToggleQueued;
            return;
        }
        animate = animate && AppWindow.IsVisible && s_uiSettings.AnimationsEnabled;
        if (ViewModel.IsFullScreen)
        {
            if (!animate || _windowed is not { } windowed || !BeginFullScreenTransition(exiting: true, windowed))
            {
                LeaveFullScreen();
            }
            return;
        }

        var wasMini = ViewModel.IsMiniMode;
        if (wasMini)
        {
            ExitMini();
        }
        MoreFlyout.Hide();
        // Leaving the mini window has just resized the window; its layout is not known yet.
        _windowed = !wasMini && _videoArea is { Width: > 1, Height: > 1 } host && ClientOriginOnScreen() is { } origin
            ? new WindowedState(host, origin, AppWindow.ClientSize)
            : null;
        if (!animate || _windowed is not { } from || !BeginFullScreenTransition(exiting: false, from))
        {
            EnterFullScreen();
        }
    }

    /// <summary>
    /// Fullscreen is the same window over the whole display, with the presenter it has: a change of presenter
    /// takes a maximized window through its restored size and has the system animate it back, both in view.
    /// A maximized window is kept inside the work area of its display: it is restored first and maximized again
    /// on the way back. Both have the window look in-between for several display frames.
    /// </summary>
    private void EnterFullScreen()
    {
        _panelOpenBeforeFullScreen = ViewModel.IsPanelOpen;
        ViewModel.IsPanelOpen = false;
        _boundsBeforeFullScreen = new RectInt32(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
        _placementBeforeFullScreen = null;
        if (IsMaximized)
        {
            _placementBeforeFullScreen = PlayerNativeMethods.GetPlacement(_hwnd);
            SuspendSystemTransitions();
            _presenter.Restore();
        }
        PlayerNativeMethods.CoverDisplay(_hwnd, DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).OuterBounds);
        PlayerNativeMethods.MarkFullScreen(_hwnd, fullScreen: true);
        ViewModel.IsFullScreen = true;
    }

    private void LeaveFullScreen()
    {
        if (_placementBeforeFullScreen is { } maximized)
        {
            SuspendSystemTransitions();
            PlayerNativeMethods.UncoverDisplay(_hwnd, maximized);
        }
        else
        {
            PlayerNativeMethods.UncoverDisplay(_hwnd, _boundsBeforeFullScreen);
        }
        // The taskbar returns above every window, the overlay of a transition included, when the shell finds
        // that the active window is no longer fullscreen. A transition tells it so once its motion has ended;
        // the taskbar is uncovered where it stands until then, like everything else.
        if (_fullScreenTransition is null)
        {
            PlayerNativeMethods.MarkFullScreen(_hwnd, fullScreen: false);
        }
        ViewModel.IsFullScreen = false;
        ViewModel.IsPanelOpen = _panelOpenBeforeFullScreen;
    }

    private RectInt32 _boundsBeforeFullScreen;

    /// <summary>The state and place of a window that was maximized before fullscreen; null when it was not.</summary>
    private PlayerNativeMethods.WINDOWPLACEMENT? _placementBeforeFullScreen;

    /// <summary>
    /// Keeps the system from animating the window while it changes between fullscreen and its windowed state. A
    /// maximized window would otherwise fade in scaled, with the desktop showing through it.
    /// </summary>
    private void SuspendSystemTransitions()
    {
        PlayerNativeMethods.SetSystemTransitions(_hwnd, enabled: false);
        if (_systemTransitionsTimer is null)
        {
            _systemTransitionsTimer = DispatcherQueue.CreateTimer();
            _systemTransitionsTimer.Interval = TimeSpan.FromMilliseconds(600);
            _systemTransitionsTimer.IsRepeating = false;
            _systemTransitionsTimer.Tick += (_, _) => PlayerNativeMethods.SetSystemTransitions(_hwnd, enabled: true);
        }
        _systemTransitionsTimer.Stop();
        _systemTransitionsTimer.Start();
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _systemTransitionsTimer;

    #region Fullscreen transition

    private static readonly TimeSpan FullScreenEnterDuration = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan FullScreenExitDuration = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan FullScreenSettleTimeout = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan ChromeFadeDuration = TimeSpan.FromMilliseconds(150);
    private static readonly Windows.UI.ViewManagement.UISettings s_uiSettings = new();

    /// <summary>A transition that has not moved on from a stage for this long is ended where it stands.</summary>
    private static readonly TimeSpan FullScreenStageTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Display frames a change of the XAML layer is given to reach the screen.</summary>
    private const int FramesToScreen = 2;

    /// <summary>
    /// The motion is shown by an overlay above all windows (<see cref="VideoZoomOverlay"/>): a live copy of the
    /// picture, scaled by the compositor, between its place in the windowed video area and its place on the whole
    /// screen. For as long as the copy moves, the player window is fullscreen and off the screen: the copy is
    /// taken from the picture at its largest, and where the motion ends on the whole screen the copy and the
    /// window show the same thing, pixel for pixel. Under the copy the overlay shows a picture of the windowed
    /// window at its place, so the motion covers and uncovers the title bar and the panel as it would those of
    /// the window itself; everything else around the copy is the real screen.
    /// The window changes between windowed and fullscreen while the copy is at its smallest: before the motion
    /// when entering, after it when leaving. The video surface changes size with the window and keeps its shape
    /// (<see cref="PlaceVideo"/>), so the copy shows the playing picture all the way through the motion. Only
    /// for the display frames of the change itself, in which the window, the surface and the copy cannot be kept
    /// in step, the overlay shows a still of the copy.
    /// </summary>
    private enum FullScreenStage
    {
        /// <summary>Entering: the picture of the windowed window is being taken.</summary>
        Capturing,

        /// <summary>Leaving: the controls over the video have been hidden and are leaving the screen.</summary>
        ChromeHidden,

        /// <summary>
        /// The copy is a still, and what the window draws over and around the video has been put where the
        /// window will have it after its change, which is on its way to the screen.
        /// </summary>
        Prepared,

        /// <summary>The copy is moving between the windowed video area and the full screen.</summary>
        Moving,

        /// <summary>The motion has ended; the layout of the window as it is now is on its way to the screen.</summary>
        Settling,
    }

    /// <summary>The window before fullscreen: where the transitions start and end.</summary>
    /// <param name="Host">The video area, in client pixels.</param>
    /// <param name="ClientOrigin">Screen position of the client area.</param>
    /// <param name="Client">Size of the client area.</param>
    private readonly record struct WindowedState(RectInt32 Host, PointInt32 ClientOrigin, SizeInt32 Client);

    /// <summary>
    /// A picture of the windowed window, its video area black, taken as it goes fullscreen. The overlay of a
    /// transition shows it where the window was and will be again, under the copy.
    /// </summary>
    private PlayerNativeMethods.ClientImage? _windowedImage;

    private void ReleaseWindowedImage()
    {
        _windowedImage?.Dispose();
        _windowedImage = null;
    }

    private sealed class FullScreenTransition(bool exiting, RectInt32 monitor, WindowedState windowed, VideoZoomOverlay overlay)
    {
        public bool Exiting { get; } = exiting;

        /// <summary>Screen rectangle of the fullscreen window.</summary>
        public RectInt32 Monitor { get; } = monitor;

        public WindowedState Windowed { get; } = windowed;

        public VideoZoomOverlay Overlay { get; } = overlay;

        /// <summary>The picture in the windowed window, in client pixels of that window.</summary>
        public RectInt32 WindowedPicture { get; set; }

        /// <summary>The picture in the fullscreen window, in client pixels of that window.</summary>
        public RectInt32 FullPicture { get; set; }

        /// <summary>The same on the screen.</summary>
        public RectInt32 FullPictureOnScreen => Offset(FullPicture, new PointInt32(Monitor.X, Monitor.Y));

        /// <summary>The player window is off the screen.</summary>
        public bool Cloaked { get; set; }

        public FullScreenStage Stage { get; set; }

        /// <summary>The step out of the stage is queued or running.</summary>
        public bool StepQueued { get; set; }

        /// <summary>Display frames spent in the stage.</summary>
        public int Frames { get; set; }

        public long StageStart { get; set; }
    }

    private WindowedState? _windowed;
    private FullScreenTransition? _fullScreenTransition;
    private bool _fullScreenToggleQueued;
    private Storyboard? _chromeFade;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _fullScreenWatchdog;

    /// <summary>The video surface is placed by the transition rather than by the layout.</summary>
    private bool _surfaceHeld;

    /// <summary>Screen position of the client area.</summary>
    private PointInt32? ClientOriginOnScreen()
    {
        var origin = default(PlayerNativeMethods.POINT);
        return PlayerNativeMethods.ClientToScreen(_hwnd, ref origin) ? new PointInt32(origin.X, origin.Y) : null;
    }

    private static RectInt32 Offset(RectInt32 rect, PointInt32 by) => new(rect.X + by.X, rect.Y + by.Y, rect.Width, rect.Height);

    /// <returns>False when the transition cannot be shown; the caller switches at once then.</returns>
    private bool BeginFullScreenTransition(bool exiting, WindowedState windowed)
    {
        if (ClientOriginOnScreen() is not { } origin || !PlayerNativeMethods.GetClientRect(_hwnd, out var client))
        {
            return false;
        }
        // Leaving, the window is the screen; entering, it will be the display it is on.
        var monitor = exiting
            ? new RectInt32(origin.X, origin.Y, client.Right, client.Bottom)
            : DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).OuterBounds;
        if (VideoZoomOverlay.Create(_hwnd, monitor) is not { } overlay)
        {
            return false;
        }
        var display = new SizeInt32(monitor.Width, monitor.Height);
        var transition = new FullScreenTransition(exiting, monitor, windowed, overlay)
        {
            WindowedPicture = PictureIn(SurfaceFor(windowed.Host, _videoSize, display), _videoSize),
            FullPicture = PictureIn(new RectInt32(0, 0, monitor.Width, monitor.Height), _videoSize),
        };

        _fullScreenTransition = transition;
        HoldDanmakuOnPicture();
        HideChromeForTransition();
        CompositionTarget.Rendering += OnFullScreenFrame;
        if (_fullScreenWatchdog is null)
        {
            _fullScreenWatchdog = DispatcherQueue.CreateTimer();
            _fullScreenWatchdog.Interval = TimeSpan.FromMilliseconds(250);
            _fullScreenWatchdog.Tick += (_, _) =>
            {
                // The window is off the screen for most of a transition, and must not stay there.
                if (_fullScreenTransition is { } current
                    && System.Diagnostics.Stopwatch.GetElapsedTime(current.StageStart) >= FullScreenStageTimeout)
                {
                    EndFullScreenTransition(fadeChrome: false);
                }
            };
        }
        _fullScreenWatchdog.Start();

        if (exiting)
        {
            // The fullscreen controls must be off the screen before the copy shows the part of the window they
            // are in.
            SetStage(transition, FullScreenStage.ChromeHidden);
            return true;
        }
        SetStage(transition, FullScreenStage.Capturing);
        var hwnd = _hwnd;
        _ = Task.Run(() => PlayerNativeMethods.ClientImage.Capture(hwnd)).ContinueWith(
            task => DispatcherQueue.TryEnqueue(() =>
            {
                var image = task.Status == TaskStatus.RanToCompletion ? task.Result : null;
                if (_fullScreenTransition != transition || transition.Stage != FullScreenStage.Capturing)
                {
                    image?.Dispose();
                    return;
                }
                StartEntering(transition, image);
            }),
            TaskScheduler.Default);
        return true;
    }

    private static void SetStage(FullScreenTransition transition, FullScreenStage stage)
    {
        transition.Stage = stage;
        transition.Frames = 0;
        transition.StageStart = System.Diagnostics.Stopwatch.GetTimestamp();
    }

    private void OnFullScreenFrame(object? sender, object e)
    {
        if (_fullScreenTransition is not { } transition)
        {
            return;
        }
        transition.Frames++;
        var due = transition.Stage switch
        {
            FullScreenStage.ChromeHidden or FullScreenStage.Prepared => transition.Frames >= FramesToScreen,
            FullScreenStage.Settling => HasSettled(transition),
            _ => false,
        };
        // The step changes windows and waits for other threads, which is not for a rendering callback (see
        // SyncSurfaceBoundsAfterLayout): it runs right after this one.
        if (!due || transition.StepQueued)
        {
            return;
        }
        transition.StepQueued = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.High, () =>
        {
            try
            {
                if (_fullScreenTransition == transition)
                {
                    StepFullScreenTransition(transition);
                }
            }
            finally
            {
                transition.StepQueued = false;
            }
        });
    }

    /// <summary>Takes the transition from the stage it has completed to the next.</summary>
    private void StepFullScreenTransition(FullScreenTransition transition)
    {
        switch (transition.Stage)
        {
            case FullScreenStage.ChromeHidden:
                StartLeaving(transition);
                break;

            case FullScreenStage.Prepared when transition.Exiting:
                ReturnUnderOverlay(transition);
                break;

            case FullScreenStage.Prepared:
                EnterUnderOverlay(transition);
                break;

            case FullScreenStage.Settling:
                // The window is on the screen under the overlay, laid out as it stays. The overlay shows what the
                // window shows there, and leaves.
                RootGrid.UpdateLayout();
                _surfaceHeld = false;
                SyncSurfaceBounds();
                if (!transition.Exiting)
                {
                    transition.Overlay.Place(transition.Monitor, transition.FullPictureOnScreen, growing: true);
                }
                PlayerNativeMethods.DwmFlush();
                transition.Overlay.Hide();
                EndFullScreenTransition(fadeChrome: true);
                break;
        }
    }

    /// <summary>
    /// Entering: the overlay takes over the look of the window, which then prepares to go fullscreen under it.
    /// </summary>
    /// <param name="image">The picture of the windowed window; null when it could not be taken.</param>
    private void StartEntering(FullScreenTransition transition, PlayerNativeMethods.ClientImage? image)
    {
        var overlay = transition.Overlay;
        var windowed = transition.Windowed;
        var hostOnScreen = Offset(windowed.Host, windowed.ClientOrigin);
        var pictureOnScreen = Offset(transition.WindowedPicture, windowed.ClientOrigin);

        // The copy is in place, over the picture it copies, before any of the overlay shows; then the frame
        // around it, and under both the picture of the window.
        overlay.SetSource(transition.WindowedPicture);
        overlay.Place(default, pictureOnScreen, growing: true);
        PlayerNativeMethods.DwmFlush();
        overlay.Place(hostOnScreen, pictureOnScreen, growing: true);
        ReleaseWindowedImage();
        if (image is not null)
        {
            // The video area is the overlay's to show.
            image.Blacken(windowed.Host);
            _windowedImage = image;
            overlay.SetBackdrop(image, new RectInt32(windowed.ClientOrigin.X, windowed.ClientOrigin.Y, image.Width, image.Height));
        }
        else
        {
            PlayerNativeMethods.DwmFlush();
        }
        PrepareWindowChange(transition);
    }

    /// <summary>
    /// Leaving: the copy goes over the picture on the whole screen, the window goes off the screen as it is, and
    /// the motion starts. The window returns to its windowed state when the motion has ended.
    /// </summary>
    private void StartLeaving(FullScreenTransition transition)
    {
        var overlay = transition.Overlay;
        var windowed = transition.Windowed;
        var monitor = transition.Monitor;

        overlay.SetSource(transition.FullPicture);
        overlay.Place(default, transition.FullPictureOnScreen, growing: true);
        PlayerNativeMethods.DwmFlush();
        overlay.Place(monitor, transition.FullPictureOnScreen, growing: true);
        if (_windowedImage is { } image)
        {
            overlay.SetBackdrop(image, new RectInt32(windowed.ClientOrigin.X, windowed.ClientOrigin.Y, image.Width, image.Height));
        }
        else
        {
            PlayerNativeMethods.DwmFlush();
        }

        PlayerNativeMethods.SetCloaked(_hwnd, true);
        transition.Cloaked = true;
        SetStage(transition, FullScreenStage.Moving);
        overlay.Animate(
            new VideoZoomOverlay.Motion(
                monitor, Offset(windowed.Host, windowed.ClientOrigin),
                transition.FullPictureOnScreen, Offset(transition.WindowedPicture, windowed.ClientOrigin),
                FullScreenExitDuration, static x => CubicBezier(0.4, 0, 0.2, 1, x), Growing: false),
            () => DispatcherQueue.TryEnqueue(() => OnFullScreenMotionEnded(transition)));
    }

    /// <summary>
    /// The window is about to change between windowed and fullscreen, with the copy at its smallest. The copy
    /// gives way to a still of itself, and what the window draws over and around the video is put where the
    /// window will have it after the change. The layout follows a change of the window some display frames late:
    /// nothing of the window as it was is in the copy when that returns.
    /// </summary>
    private void PrepareWindowChange(FullScreenTransition transition)
    {
        // Leaving, the motion has ended and the wait for a new picture goes unseen. Entering, it would hold up the
        // start of the motion.
        transition.Overlay.Freeze(onNewPicture: transition.Exiting);
        if (transition.Exiting)
        {
            HoldDanmakuAt(transition.WindowedPicture);
        }
        else
        {
            // The title bar and the panel would lie over the picture of the fullscreen window until the layout
            // takes them away.
            Header.Opacity = 0;
            RightPanel.Opacity = 0;
            RootGrid.BorderThickness = new Thickness(0);
            HoldDanmakuAt(transition.FullPicture);
        }
        SetStage(transition, FullScreenStage.Prepared);
    }

    /// <summary>
    /// Entering: the window goes off the screen and becomes fullscreen there; the copy returns, taken from the
    /// picture of the fullscreen window, and the motion starts.
    /// </summary>
    private void EnterUnderOverlay(FullScreenTransition transition)
    {
        var overlay = transition.Overlay;
        var windowed = transition.Windowed;
        var monitor = transition.Monitor;

        PlayerNativeMethods.SetCloaked(_hwnd, true);
        transition.Cloaked = true;

        var started = false;
        void Start()
        {
            if (started)
            {
                return;
            }
            started = true;
            overlay.Thaw(FollowWindow(null) ?? transition.FullPicture, SurfaceFitted());
            // Decelerates into the full screen.
            overlay.Animate(
                new VideoZoomOverlay.Motion(
                    Offset(windowed.Host, windowed.ClientOrigin), monitor,
                    Offset(transition.WindowedPicture, windowed.ClientOrigin), transition.FullPictureOnScreen,
                    FullScreenEnterDuration, static x => CubicBezier(0.2, 0, 0, 1, x), Growing: true),
                () => DispatcherQueue.TryEnqueue(() => OnFullScreenMotionEnded(transition)));
        }

        // The motion starts as soon as the window is fullscreen, which is early in the change: this thread goes
        // on working at the window for several display frames after that.
        PlayerNativeMethods.Follow(_hwnd, () =>
        {
            if (PlayerNativeMethods.GetClientRect(_hwnd, out var client)
                && client.Right == monitor.Width && client.Bottom == monitor.Height)
            {
                Start();
            }
        });
        EnterFullScreen();
        PlayerNativeMethods.Follow(_hwnd, null);
        if (_fullScreenTransition != transition)
        {
            return;
        }
        // Whatever size the window has taken, it is what the copy grows into.
        Start();
        SetStage(transition, FullScreenStage.Moving);
        FollowDrawnPicture(transition);
    }

    /// <summary>
    /// Leaving: off the screen, the window returns to its windowed place, where the overlay covers it; the copy
    /// returns, taken from the picture of the windowed window, and the window comes back to draw for the screen.
    /// </summary>
    private void ReturnUnderOverlay(FullScreenTransition transition)
    {
        var overlay = transition.Overlay;
        var windowed = transition.Windowed;

        var returned = false;
        PlayerNativeMethods.Follow(_hwnd, () =>
        {
            if (!returned && PlayerNativeMethods.GetClientRect(_hwnd, out var client)
                && client.Right == windowed.Client.Width && client.Bottom == windowed.Client.Height
                && FollowWindow(windowed.Host) is { } picture)
            {
                returned = true;
                overlay.Thaw(picture, SurfaceFitted());
            }
        });
        LeaveFullScreen();
        PlayerNativeMethods.Follow(_hwnd, null);
        if (_fullScreenTransition != transition)
        {
            return;
        }
        // Once more for the window as the change has left it.
        overlay.Thaw(FollowWindow(windowed.Host) ?? transition.WindowedPicture, SurfaceFitted());
        PlayerNativeMethods.SetCloaked(_hwnd, false);
        transition.Cloaked = false;
        SetStage(transition, FullScreenStage.Settling);
    }

    /// <summary>
    /// The window has changed under the overlay: the surface takes its place in the window as it is now.
    /// </summary>
    /// <param name="area">The video area in the window, in client pixels; null for all of the client area.</param>
    /// <returns>The picture in the window, in client pixels; null when the window has no size.</returns>
    private RectInt32? FollowWindow(RectInt32? area)
    {
        if (!PlayerNativeMethods.GetClientRect(_hwnd, out var client) || client.Right <= 1 || client.Bottom <= 1)
        {
            return null;
        }
        PlaceVideo(area ?? new RectInt32(0, 0, client.Right, client.Bottom));
        return PictureIn(_surface.Bounds, _videoSize);
    }

    /// <summary>
    /// Tells, on any thread, whether what is rendered into on the surface has the size the surface has now. The
    /// picture of a quality change in progress, on the cover, takes a new size in its own time and stands in a
    /// corner of the surface until then.
    /// </summary>
    private Func<bool> SurfaceFitted()
    {
        var surface = _surface;
        var size = new SizeInt32(surface.Bounds.Width, surface.Bounds.Height);
        return () => surface.IsFitted(size);
    }

    private void OnFullScreenMotionEnded(FullScreenTransition transition)
    {
        if (_fullScreenTransition != transition || transition.Stage != FullScreenStage.Moving)
        {
            return;
        }
        if (transition.Exiting)
        {
            PrepareWindowChange(transition);
            return;
        }
        // The overlay covers the window, which comes back to draw for the screen.
        PlayerNativeMethods.SetCloaked(_hwnd, false);
        transition.Cloaked = false;
        SetStage(transition, FullScreenStage.Settling);
    }

    /// <summary>
    /// Entering: once mpv draws at the size of the fullscreen surface, the copy is taken from where it puts the
    /// picture and the motion ends there, which can be a pixel off where it was expected.
    /// </summary>
    private void FollowDrawnPicture(FullScreenTransition transition)
    {
        var mpv = _mpv;
        var surface = _surface.Bounds;
        _ = Task.Run(() =>
        {
            RectInt32? drawn = null;
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                // Reading waits for mpv's playback loop.
                while (drawn is null && System.Diagnostics.Stopwatch.GetElapsedTime(start) < FullScreenSettleTimeout)
                {
                    if (mpv.GetPropertyDouble("osd-dimensions/w") is { } width && Math.Abs(width - surface.Width) < 1
                        && mpv.GetPropertyDouble("osd-dimensions/h") is { } height && Math.Abs(height - surface.Height) < 1
                        && mpv.GetPropertyDouble("osd-dimensions/ml") is { } left
                        && mpv.GetPropertyDouble("osd-dimensions/mt") is { } top
                        && mpv.GetPropertyDouble("osd-dimensions/mr") is { } right
                        && mpv.GetPropertyDouble("osd-dimensions/mb") is { } bottom)
                    {
                        drawn = new RectInt32(
                            surface.X + (int)left, surface.Y + (int)top, (int)(width - left - right), (int)(height - top - bottom));
                    }
                    else
                    {
                        Thread.Sleep(2);
                    }
                }
            }
            catch (ObjectDisposedException)
            {
            }
            if (drawn is not { Width: > 0, Height: > 0 } picture)
            {
                return;
            }
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_fullScreenTransition != transition || picture == transition.FullPicture || _surface.Bounds != surface)
                {
                    return;
                }
                transition.FullPicture = picture;
                transition.Overlay.SetSource(picture);
                transition.Overlay.Retarget(transition.Monitor, transition.FullPictureOnScreen);
            });
        });
    }

    /// <summary>
    /// True once the XAML layer is laid out for the window as it is now and has had time to reach the screen,
    /// and nothing of the shell is left above a window that has become fullscreen.
    /// </summary>
    private bool HasSettled(FullScreenTransition transition)
    {
        if (System.Diagnostics.Stopwatch.GetElapsedTime(transition.StageStart) >= FullScreenSettleTimeout)
        {
            return true;
        }
        if (!PlayerNativeMethods.GetClientRect(_hwnd, out var client) || RootGrid.XamlRoot is not { } root
            || Math.Abs(RootGrid.ActualWidth * root.RasterizationScale - client.Right) > 2
            || Math.Abs(RootGrid.ActualHeight * root.RasterizationScale - client.Bottom) > 2
            || (!transition.Exiting && PlayerNativeMethods.IsTaskbarOver(transition.Monitor)))
        {
            transition.Frames = 0;
            return false;
        }
        return transition.Frames > FramesToScreen;
    }

    /// <summary>Ends the transition in the state it was heading for and hands the surface back to the layout.</summary>
    /// <param name="fadeChrome">False shows the controls over the video at once.</param>
    private void EndFullScreenTransition(bool fadeChrome)
    {
        if (_fullScreenTransition is not { } transition)
        {
            return;
        }
        CompositionTarget.Rendering -= OnFullScreenFrame;
        _fullScreenWatchdog?.Stop();
        _fullScreenTransition = null;
        PlayerNativeMethods.Follow(_hwnd, null);
        if (transition.Exiting && ViewModel.IsFullScreen)
        {
            LeaveFullScreen();
        }
        else if (!transition.Exiting && !ViewModel.IsFullScreen)
        {
            EnterFullScreen();
        }
        RootGrid.UpdateLayout();
        _surfaceHeld = false;
        SyncSurfaceBounds();
        _danmaku.SetViewport(null);
        if (transition.Cloaked)
        {
            PlayerNativeMethods.SetCloaked(_hwnd, false);
        }
        transition.Overlay.Dispose();
        if (transition.Exiting)
        {
            PlayerNativeMethods.MarkFullScreen(_hwnd, fullScreen: false);
            ReleaseWindowedImage();
        }
        ShowChromeAfterTransition(fadeChrome);

        if (_fullScreenToggleQueued)
        {
            _fullScreenToggleQueued = false;
            ToggleFullScreen();
        }
    }

    /// <summary>
    /// The controls over the video are laid out for the window as it will be, and would be magnified with the
    /// video, so they are hidden until the transition has ended.
    /// </summary>
    private void HideChromeForTransition()
    {
        _surfaceHeld = true;
        // A finished fade still holds the opacity at 1.
        _chromeFade?.Stop();
        _chromeFade = null;
        Wrap.IsHitTestVisible = false;
        Controls.Opacity = 0;
        PanelToggle.Opacity = 0;
    }

    private void ShowChromeAfterTransition(bool fade)
    {
        Wrap.IsHitTestVisible = true;
        Header.Opacity = 1;
        RightPanel.Opacity = 1;
        Controls.Opacity = 1;
        PanelToggle.Opacity = 1;
        if (!fade)
        {
            return;
        }
        var storyboard = new Storyboard();
        foreach (var element in new UIElement[] { Controls, PanelToggle })
        {
            var animation = new DoubleAnimation { From = 0, To = 1, Duration = ChromeFadeDuration };
            Storyboard.SetTarget(animation, element);
            Storyboard.SetTargetProperty(animation, "Opacity");
            storyboard.Children.Add(animation);
        }
        _chromeFade = storyboard;
        storyboard.Begin();
    }

    /// <summary>CSS cubic-bezier(x1, y1, x2, y2) at <paramref name="x"/>.</summary>
    private static double CubicBezier(double x1, double y1, double x2, double y2, double x)
    {
        // The curve is given by its parameter; bisection finds the one whose x is the progress.
        double low = 0, high = 1, t = x;
        for (var i = 0; i < 24; i++)
        {
            if (Component(x1, x2, t) < x)
            {
                low = t;
            }
            else
            {
                high = t;
            }
            t = (low + high) / 2;
        }
        return Component(y1, y2, t);

        static double Component(double p1, double p2, double t)
        {
            var u = 1 - t;
            return 3 * u * u * t * p1 + 3 * u * t * t * p2 + t * t * t;
        }
    }

    #endregion

    private void ToggleMaximize()
    {
        if (ViewModel.IsFullScreen)
        {
            return;
        }
        if (ViewModel.IsMiniMode)
        {
            ExitMini();
        }
        if (IsMaximized)
        {
            _presenter.Restore();
        }
        else
        {
            _presenter.Maximize();
        }
    }

    private void UpdateMaximizeButton()
    {
        var maximized = IsMaximized;
        MaximizeButton.Tag = maximized ? "WindowRestore" : "WindowMaximize";
        BiliToolTip.SetText(MaximizeButton, maximized ? "还原" : "最大化");
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => _presenter.Minimize();

    private void OnMaximizeClick(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void OnCloseClick(object sender, RoutedEventArgs e) => HideWindow();

    private void OnHistoryBackClick(object sender, RoutedEventArgs e) => ViewModel.MoveHistory(-1);

    private void OnHistoryForwardClick(object sender, RoutedEventArgs e) => ViewModel.MoveHistory(1);

    /// <summary>回到主界面: clears always-on-top and brings the main window forward; the player keeps its place and state.</summary>
    private void OnHomeClick(object sender, RoutedEventArgs e) => GoToMain();

    private void GoToMain()
    {
        ViewModel.IsPinned = false;
        BringMainWindowToFront();
    }

    private static void BringMainWindowToFront()
    {
        if (App.MainWindow is not { } main)
        {
            return;
        }
        if (main.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
        {
            presenter.Restore();
        }
        main.AppWindow.Show();
        main.Activate();
    }

    #endregion

    #region Title bar menu (theme)

    private enum PlayerTheme
    {
        Dark,
        Light,
        FollowMain,
    }

    // The menu button keeps its highlight while the menu is open.
    private void OnMoreFlyoutOpened(object? sender, object e)
        => VisualStateManager.GoToState(MoreButton, "Held", true);

    private void OnMoreFlyoutClosed(object? sender, object e)
    {
        VisualStateManager.GoToState(MoreButton, "Released", true);
        ThemeFlyout.Hide();
    }

    private void OnThemeMenuItemPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        foreach (var option in ThemeOptions.Children.OfType<Button>())
        {
            var active = (string)option.Tag == _theme.ToString();
            if (active)
            {
                option.Foreground = ThemeBrush("BrandPinkBrush");
                option.Background = ThemeBrush("GraphBgThickBrush");
            }
            else
            {
                option.ClearValue(Control.ForegroundProperty);
                option.ClearValue(Control.BackgroundProperty);
            }
        }
        FlyoutBase.ShowAttachedFlyout(ThemeMenuItem);
    }

    // The theme item keeps its hover background while its sub-menu is open.
    private void OnThemeFlyoutOpened(object? sender, object e)
        => ThemeMenuItem.Background = ThemeBrush("GraphBgThickBrush");

    private void OnThemeFlyoutClosed(object? sender, object e)
        => ThemeMenuItem.ClearValue(Control.BackgroundProperty);

    private Brush ThemeBrush(string key) => BiliNative.App.Controls.ThemeBrushes.Get(RootGrid, key);

    private void OnThemeOptionClick(object sender, RoutedEventArgs e)
    {
        _theme = Enum.Parse<PlayerTheme>((string)((Button)sender).Tag);
        AppSettings.Current.PlayerTheme = _theme switch
        {
            PlayerTheme.Dark => "dark",
            PlayerTheme.Light => "light",
            _ => null,
        };
        AppSettings.Current.Save();
        ApplyTheme();
        ThemeFlyout.Hide();
        MoreFlyout.Hide();
    }

    private void ApplyTheme()
    {
        ThemeValueText.Text = _theme switch
        {
            PlayerTheme.Dark => "深色模式",
            PlayerTheme.Light => "浅色模式",
            _ => "跟随主界面",
        };
        if (_followedMainRoot is not null)
        {
            _followedMainRoot.ActualThemeChanged -= OnMainThemeChanged;
            _followedMainRoot = null;
        }
        switch (_theme)
        {
            case PlayerTheme.Dark:
                RootGrid.RequestedTheme = ElementTheme.Dark;
                break;
            case PlayerTheme.Light:
                RootGrid.RequestedTheme = ElementTheme.Light;
                break;
            case PlayerTheme.FollowMain:
                _followedMainRoot = App.MainWindow?.Content as FrameworkElement;
                if (_followedMainRoot is not null)
                {
                    _followedMainRoot.ActualThemeChanged += OnMainThemeChanged;
                }
                OnMainThemeChanged(_followedMainRoot!, null!);
                break;
        }
    }

    private void OnMainThemeChanged(FrameworkElement sender, object args)
        => RootGrid.RequestedTheme = sender?.ActualTheme ?? ElementTheme.Dark;

    #endregion

    #region Dialogs

    private UserControl[] Dialogs => [OfflineDialog, CoinPanel, FavoritePanel, SharePanel];

    /// <summary>A dialog or the picture preview covers the window and takes the keyboard.</summary>
    private bool IsDialogOpen => Lightbox.IsOpen || Dialogs.Any(d => d.Visibility == Visibility.Visible);

    /// <summary>Login and confirmation popups open over this window.</summary>
    private int _modalPopups;

    private void ShowDialog(UserControl dialog)
    {
        CloseDialogs();
        dialog.Visibility = Visibility.Visible;
        OnOverlayShown();
    }

    /// <summary>A dialog or the picture preview has just covered the window.</summary>
    private void OnOverlayShown()
    {
        UpdateDragRegions();
        // Once now and once after the window has handled the changed drag areas.
        KeepSurfaceBelowContent();
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, KeepSurfaceBelowContent);
    }

    private void CloseDialogs()
    {
        if (!IsDialogOpen)
        {
            return;
        }
        FavoritePanel.Cancel();
        Lightbox.Close(animate: false);
        foreach (var dialog in Dialogs)
        {
            dialog.Visibility = Visibility.Collapsed;
        }
        UpdateDragRegions();
        FocusRoot.Focus(FocusState.Programmatic);
    }

    /// <summary>Opens the preview of a comment's pictures on the one at <paramref name="index"/>.</summary>
    private void ShowLightbox(IReadOnlyList<CommentPicture> pictures, int index)
    {
        if (IsDialogOpen)
        {
            return;
        }
        Lightbox.Show(pictures, index);
        OnOverlayShown();
        // Keys must reach the window's handler, which passes them to the preview, rather than a comment box.
        FocusRoot.Focus(FocusState.Programmatic);
    }

    /// <summary>投币 (button or W): the dialog opens while coins can still be given.</summary>
    private async Task OpenCoinDialogAsync()
    {
        if (IsDialogOpen || !await _actions.PrepareCoinAsync() || IsDialogOpen)
        {
            return;
        }
        CoinPanel.Show(ViewModel.MaxCoins - ViewModel.CoinsGiven, AccountService.Profile?.Coins ?? 0);
        ShowDialog(CoinPanel);
    }

    private async Task ConfirmCoinsAsync(int count, bool alsoLike)
    {
        CoinPanel.SetBusy(true);
        if (await _actions.AddCoinsAsync(count, alsoLike))
        {
            CloseDialogs();
        }
        CoinPanel.SetBusy(false);
    }

    /// <summary>收藏 (button or E): the folder dialog for the current video.</summary>
    private async Task OpenFavoriteDialogAsync()
    {
        if (IsDialogOpen || !await _actions.PrepareFavoriteAsync() || IsDialogOpen || ViewModel.Detail is not { } detail)
        {
            return;
        }
        FavoritePanel.Show(detail.Aid, token => _actions.LoadFavoriteFoldersAsync(detail.Aid, token));
        ShowDialog(FavoritePanel);
    }

    private async Task SaveFavoritesAsync(FavoriteChange change)
    {
        FavoritePanel.SetBusy(true);
        if (await _actions.SaveFavoritesAsync(change.Aid, change.Add, change.Remove, change.FavoritedAfter))
        {
            CloseDialogs();
        }
        FavoritePanel.SetBusy(false);
    }

    /// <summary>分享 (button or V).</summary>
    private void OpenShareDialog()
    {
        if (IsDialogOpen || ViewModel.Detail is not { } detail)
        {
            return;
        }
        SharePanel.Show(detail, ViewModel.CurrentCid);
        ShowDialog(SharePanel);
    }

    private void ShowOfflineDialog()
    {
        if (ViewModel.Detail is not { } detail)
        {
            return;
        }
        OfflineDialog.Show(detail, ViewModel.CurrentCid, IsPartCached);
        ShowDialog(OfflineDialog);
    }

    private static bool IsPartCached(long cid, MediaKind kind)
        => App.DownloadsReady is { IsCompletedSuccessfully: true, Result: true }
           && App.Downloads.Contains(cid, kind.ToDownloadKind());

    /// <summary>
    /// Queues one download per selected part, confirms with a toast and shows 我的 → 离线缓存 → 正在缓存 in the
    /// main window without bringing it to the front.
    /// </summary>
    private async Task StartDownloadsAsync(VideoDetail detail, OfflineCacheSelection selection)
    {
        if (!await App.DownloadsReady)
        {
            Controls.ShowToast("下载失败，请稍后重试");
            return;
        }

        var kind = selection.AudioOnly ? DownloadKind.AudioOnly : DownloadKind.Video;
        var requests = detail.Parts
            .Where(part => selection.Cids.Contains(part.Cid))
            .Select(part =>
            {
                var request = new DownloadRequest
                {
                    Bvid = detail.Bvid,
                    Aid = detail.Aid,
                    Cid = part.Cid,
                    Page = part.Page,
                    PartCount = detail.Parts.Count,
                    PartTitle = part.Title,
                    Title = detail.Title,
                    CoverUrl = detail.Cover,
                    OwnerMid = detail.Owner.Mid,
                    OwnerName = detail.Owner.Name,
                    DurationSeconds = part.DurationSeconds,
                    Kind = kind,
                };
                return selection.Qn is { } qn ? request with { Quality = qn } : request;
            })
            .ToList();

        IReadOnlyList<DownloadJob> created;
        try
        {
            created = App.Downloads.Enqueue(requests);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Write("download", $"enqueue failed: {ex.Message}");
            Controls.ShowToast("下载失败，请稍后重试");
            return;
        }

        Controls.ShowToast(created.Count > 0 ? "已开始下载" : "已在下载列表中", DownloadToastDuration);
        App.MainWindow?.Navigate(AppRoutes.Mine, new NavigationArgs(MinePage.DownloadTasksParameter));
    }


    /// <summary>「我的下载」: main window download page, brought to the front.</summary>
    private static void OpenMyDownloads()
    {
        App.MainWindow?.Navigate(AppRoutes.Mine, new NavigationArgs(MinePage.DownloadParameter));
        BringMainWindowToFront();
    }

    #endregion

    #region Pointer over window (mini drag strip)

    private void OnVideoPointerEntered(object sender, PointerRoutedEventArgs e) => SetPointerOverWindow(true);

    private void OnVideoPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!PlayerNativeMethods.IsCursorOver(_hwnd))
        {
            SetPointerOverWindow(false);
        }
    }

    private void SetPointerOverWindow(bool over)
    {
        MiniDragBar.Opacity = over ? 1 : 0;
    }

    #endregion

    #region Drag regions

    /// <summary>
    /// Normal layout: the title bar drags, its buttons stay clickable. Mini layout: the 55px strip drags.
    /// Fullscreen: no drag region. Under a dialog, the picture preview or a modal popup nothing drags and every
    /// press goes to the mask.
    /// </summary>
    private void UpdateDragRegions()
    {
        if (RootGrid.XamlRoot is null)
        {
            return;
        }
        var scale = RootGrid.XamlRoot.RasterizationScale;
        var source = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        if (ViewModel.IsFullScreen)
        {
            source.ClearRegionRects(NonClientRegionKind.Caption);
            source.ClearRegionRects(NonClientRegionKind.Passthrough);
            return;
        }
        if (IsDialogOpen || _modalPopups > 0)
        {
            ModalLayer.BlockDragRegions(AppWindow);
            return;
        }
        if (_miniLayout)
        {
            source.SetRegionRects(NonClientRegionKind.Caption, [ToRect(MiniDragBar, scale)]);
            source.SetRegionRects(NonClientRegionKind.Passthrough, [ToRect(MiniHomeButton, scale), ToRect(MiniRightGroup, scale)]);
        }
        else
        {
            source.SetRegionRects(NonClientRegionKind.Caption, [ToRect(Header, scale)]);
            source.SetRegionRects(NonClientRegionKind.Passthrough, [ToRect(HeaderLeft, scale), ToRect(HeaderRight, scale)]);
        }
    }

    private static RectInt32 ToRect(FrameworkElement element, double scale)
    {
        var bounds = element.TransformToVisual(null).TransformBounds(
            new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));
        return new RectInt32(
            (int)Math.Round(bounds.X * scale),
            (int)Math.Round(bounds.Y * scale),
            (int)Math.Round(bounds.Width * scale),
            (int)Math.Round(bounds.Height * scale));
    }

    #endregion

    #region Keyboard

    private const VirtualKey CommaKey = (VirtualKey)188;
    private const VirtualKey PeriodKey = (VirtualKey)190;
    private const VirtualKey BracketLeftKey = (VirtualKey)219;
    private const VirtualKey BracketRightKey = (VirtualKey)221;
    private const VirtualKey MediaPlayPauseKey = (VirtualKey)179;

    /// <summary>Playback speed while → is held.</summary>
    private const double HoldSpeed = 2.0;

    private static bool IsDown(VirtualKey key)
        => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private readonly WindowKeyboardFocus _keyboard;

    private bool IsTextInputFocused() => _keyboard.IsTextEntryFocused;

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // The picture preview takes every key, so no shortcut acts on the player behind it.
        if (Lightbox.IsOpen)
        {
            Lightbox.HandleKey(e.Key);
            e.Handled = true;
            return;
        }
        // The shortcuts act on the video, which a space page covers; Esc goes back to it.
        if (ViewModel.SpaceMid != 0)
        {
            if (e.Key == VirtualKey.Escape)
            {
                ViewModel.MoveHistory(-1);
                e.Handled = true;
            }
            return;
        }
        if (IsTextInputFocused() || IsDown(VirtualKey.Control) || IsDown(VirtualKey.Menu) || IsDown(VirtualKey.LeftWindows) || IsDown(VirtualKey.RightWindows))
        {
            return;
        }
        var shift = IsDown(VirtualKey.Shift);
        var repeat = e.KeyStatus.WasKeyDown;
        var vm = ViewModel;

        if (IsDialogOpen)
        {
            switch (e.Key)
            {
                case VirtualKey.Escape when OfflineDialog.Visibility == Visibility.Visible && OfflineDialog.IsDropdownOpen:
                    OfflineDialog.CloseDropdown();
                    break;
                case VirtualKey.Escape:
                    CloseDialogs();
                    break;
                case VirtualKey.W when !repeat && CoinPanel.Visibility == Visibility.Visible:
                    CoinPanel.Confirm();
                    break;
                case VirtualKey.E when !repeat && FavoritePanel.Visibility == Visibility.Visible:
                    FavoritePanel.Save();
                    break;
                case VirtualKey.V when !repeat && SharePanel.Visibility == Visibility.Visible:
                    SharePanel.CopyLink();
                    break;
                default:
                    return;
            }
            e.Handled = true;
            return;
        }

        var handled = true;
        switch (e.Key)
        {
            case VirtualKey.Space:
            case MediaPlayPauseKey:
                if (!repeat)
                {
                    Controls.TogglePlayback();
                }
                break;
            case VirtualKey.Right when shift:
                vm.StepSpeed(up: true);
                Controls.ShowSpeedOsd();
                break;
            case VirtualKey.Left when shift:
                vm.StepSpeed(up: false);
                Controls.ShowSpeedOsd();
                break;
            case VirtualKey.Right:
                if (repeat && !_rightKeyHeld && vm.HoldRightToSpeed)
                {
                    _rightKeyHeld = true;
                    _speedBeforeHold = vm.Speed;
                    vm.Speed = HoldSpeed;
                    Controls.ShowHoldSpeedOsd(HoldSpeed);
                }
                break;
            case VirtualKey.Left:
                vm.SeekBy(-5);
                Controls.ShowSeekOsd(-5);
                break;
            case VirtualKey.Up:
                vm.StepVolume(up: true);
                Controls.ShowVolumeOsd();
                break;
            case VirtualKey.Down:
                vm.StepVolume(up: false);
                Controls.ShowVolumeOsd();
                break;
            case VirtualKey.Number1 when shift:
                vm.SetSpeed(1.0);
                Controls.ShowSpeedOsd();
                break;
            case VirtualKey.Number2 when shift:
                vm.SetSpeed(2.0);
                Controls.ShowSpeedOsd();
                break;
            case BracketLeftKey:
            case CommaKey when !shift:
                vm.MoveEpisode(-1);
                break;
            case BracketRightKey:
            case PeriodKey when !shift:
                vm.MoveEpisode(1);
                break;
            case VirtualKey.F when !repeat:
                ToggleFullScreen();
                break;
            case VirtualKey.Tab when !shift:
                if (!repeat && !_miniLayout)
                {
                    SetVideoInfoWanted(!_videoInfoWanted);
                }
                break;
            case VirtualKey.Escape:
                if (!Controls.ClosePinnedPopup() && vm.IsFullScreen)
                {
                    ToggleFullScreen();
                }
                break;
            case CommaKey when shift:
                vm.MoveHistory(-1);
                break;
            case PeriodKey when shift:
                vm.MoveHistory(1);
                break;
            case VirtualKey.Enter:
                Controls.FocusDanmakuInput();
                break;
            case VirtualKey.D when !repeat:
                vm.ToggleDanmaku();
                break;
            case VirtualKey.M when !repeat:
                vm.ToggleMute();
                Controls.ShowVolumeOsd();
                break;
            case VirtualKey.Q when !repeat:
                RightPanel.BeginLikeKeyHold(VirtualKey.Q, tapLikes: true);
                break;
            case VirtualKey.R when !repeat:
                RightPanel.BeginLikeKeyHold(VirtualKey.R, tapLikes: false);
                break;
            case VirtualKey.W when !repeat:
                _ = OpenCoinDialogAsync();
                break;
            case VirtualKey.E when !repeat:
                _ = OpenFavoriteDialogAsync();
                break;
            case VirtualKey.V when !repeat:
                OpenShareDialog();
                break;
            case VirtualKey.X when !repeat:
                TogglePanelTab(PlayerPanelTab.Intro);
                break;
            case VirtualKey.C when !repeat:
                TogglePanelTab(PlayerPanelTab.Comments);
                break;
            case VirtualKey.S when !repeat:
                if (!vm.IsFullScreen)
                {
                    ToggleMini();
                }
                break;
            case VirtualKey.G when !repeat:
                ToggleMaximize();
                break;
            case VirtualKey.A when !repeat:
                GoToMain();
                break;
            case VirtualKey.B when !repeat:
                BringMainWindowToFront();
                break;
            default:
                handled = false;
                break;
        }
        if (handled)
        {
            e.Handled = true;
            if (!_miniLayout && e.Key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Space)
            {
                Controls.Flash(3000);
            }
        }
    }

    private void OnKeyUp(object sender, KeyRoutedEventArgs e)
    {
        // Ends a like or triple hold wherever the focus is by now.
        RightPanel.EndLikeKeyHold(e.Key);
        if (e.Key != VirtualKey.Right || IsTextInputFocused() || IsDialogOpen || IsDown(VirtualKey.Shift) || ViewModel.SpaceMid != 0)
        {
            return;
        }
        if (_rightKeyHeld)
        {
            _rightKeyHeld = false;
            ViewModel.Speed = _speedBeforeHold;
            Controls.HideOsd();
        }
        else
        {
            ViewModel.SeekBy(5);
            Controls.ShowSeekOsd(5);
        }
        e.Handled = true;
    }

    #endregion
}
