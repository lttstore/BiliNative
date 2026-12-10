using System.ComponentModel;
using System.Numerics;
using BiliNative.App.Player.Tuning;
using BiliNative.App.Services;
using BiliNative.Network.Playback;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace BiliNative.App.Player.Controls;

/// <summary>
/// XAML layer drawn above the video host: control bar, its popups, toast and the shadow progress strip.
/// Owns the auto-hide behaviour of the control bar.
/// </summary>
public sealed partial class PlayerControlsOverlay : UserControl
{
    private const double FullDanmakuBarMinWidth = 800;

    /// <summary>Tooltip of the controls that 省电 turns off.</summary>
    private const string PowerSavingUnavailable = "在省电模式下已禁用";

    private static readonly TimeSpan DefaultToastDuration = TimeSpan.FromSeconds(2);

    private readonly DispatcherQueueTimer _hideTimer;
    private readonly DispatcherQueueTimer _toastTimer;
    private readonly DispatcherQueueTimer _qualityNoticeTimer;
    private readonly DispatcherQueueTimer _osdTimer;
    private readonly DispatcherQueueTimer _pictureSaveTimer;
    private readonly DispatcherQueueTimer _controlLeaveTimer;
    private bool _pictureUnsaved;
    private static readonly TimeSpan OsdDuration = TimeSpan.FromMilliseconds(1500);
    private const double OsdBottomRatio = 0.15;
    private const double OsdControlBarGap = 12;
    private bool _osdPersistent;
    private double _seekTotal;
    private readonly List<HoverPopup> _hoverPopups = [];

    /// <summary>Time a hover popup stays after the pointer left its host; re-entering the host keeps it open.</summary>
    private static readonly TimeSpan PopupCloseDelay = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Time the 插帧 menu stays after the pointer left its host: it sits right above its button, so the pointer
    /// never has to leave the host on the way in.
    /// </summary>
    private static readonly TimeSpan FrameRateCloseDelay = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// Time the pointer has to stay off the control bar before its popups close. WinUI can report the pointer
    /// leaving and right away entering again while it rests on the bar, which happens about every half second
    /// over the player; closing at once would drop the popup under the pointer.
    /// </summary>
    private static readonly TimeSpan ControlLeaveDelay = TimeSpan.FromMilliseconds(100);

    /// <summary>Taps on a popup trigger closer together than this count as one (milliseconds).</summary>
    private const int PopupToggleInterval = 250;

    private int _danmakuColor = 0xFFFFFF;
    private int _danmakuFontSize = DanmakuDraft.StandardFontSize;
    private BiliNative.Network.Models.DanmakuMode _danmakuMode = BiliNative.Network.Models.DanmakuMode.Scroll;
    private bool _danmakuSending;
    private bool _controlsVisible = true;
    private bool _pointerOverControls;
    private bool _windowActive = true;
    private bool _miniLayout;
    private bool _danmakuExpanded;
    private bool _syncing;

    /// <summary>Time without a picture slider change before the adjustment is written to the settings file.</summary>
    private static readonly TimeSpan PictureSaveDelay = TimeSpan.FromMilliseconds(500);

    public PlayerControlsOverlay()
    {
        InitializeComponent();

        var queue = DispatcherQueue.GetForCurrentThread();
        _hideTimer = queue.CreateTimer();
        _hideTimer.IsRepeating = false;
        _hideTimer.Tick += (_, _) => HideIfIdle();
        _controlLeaveTimer = queue.CreateTimer();
        _controlLeaveTimer.IsRepeating = false;
        _controlLeaveTimer.Interval = ControlLeaveDelay;
        _controlLeaveTimer.Tick += (_, _) =>
        {
            if (!_pointerOverControls)
            {
                CloseAllPopups(keepPinned: true);
            }
        };
        _toastTimer = queue.CreateTimer();
        _toastTimer.IsRepeating = false;
        _toastTimer.Tick += (_, _) => HideToast();
        _qualityNoticeTimer = queue.CreateTimer();
        _qualityNoticeTimer.IsRepeating = false;
        _qualityNoticeTimer.Interval = QualityNoticeDuration;
        _qualityNoticeTimer.Tick += (_, _) => QualityNotice.Opacity = 0;
        _osdTimer = queue.CreateTimer();
        _osdTimer.IsRepeating = false;
        _osdTimer.Interval = OsdDuration;
        _osdTimer.Tick += (_, _) => HideOsd();
        Surface.SizeChanged += (_, _) =>
        {
            PlaceOsd();
            PlacePausedIndicator();
        };
        ControlWrap.SizeChanged += (_, _) => PlacePausedIndicator();

        RegisterHoverPopup(QualityHost, QualityPopup, QualityBridge, KeepPointerOver(QualityButton), pinOnTap: true);
        RegisterHoverPopup(SpeedHost, SpeedPopup, SpeedBridge, KeepPointerOver(SpeedButton), pinOnTap: true);
        RegisterHoverPopup(FrameRateHost, FrameRatePopup, FrameRateBridge, hovered => VisualStateManager.GoToState(
                FrameRateButton,
                (FrameRateButton.IsChecked == true ? "Checked" : string.Empty) +
                    (!FrameRateButton.IsEnabled ? "Disabled" : hovered ? "PointerOver" : FrameRateButton.IsChecked == true ? string.Empty : "Normal"),
                true),
            pinOnTap: true, canOpen: () => FrameRateButton.IsEnabled, closeDelay: FrameRateCloseDelay);
        RegisterHoverPopup(SubtitleHost, SubtitlePopup, SubtitleBridge, KeepPointerOver(SubtitleButton), pinOnTap: true);
        RegisterHoverPopup(SettingHost, SettingPopup, SettingBridge, KeepPointerOver(SettingButton), pinOnTap: true);
        // A tap on the volume button mutes and one on the style button focuses the input, so these two do not pin.
        RegisterHoverPopup(VolumeHost, VolumePopup, VolumeBridge, KeepPointerOver(VolumeButton));
        var danmakuSettingIconBrush = new SolidColorBrush(ColorHelperArgb(0xE6));
        DanmakuSettingIcon.Foreground = danmakuSettingIconBrush;
        RegisterHoverPopup(DanmakuSettingHost, DanmakuSettingPopup, DanmakuSettingBridge,
            hovered => danmakuSettingIconBrush.Color = ColorHelperArgb(hovered ? (byte)0xFF : (byte)0xE6), pinOnTap: true);
        RegisterHoverPopup(DanmakuStyleHost, DanmakuStylePopup, DanmakuStyleBridge, hovered => DanmakuStyleGlyph.Opacity = hovered ? 1 : 0.9);
        Surface.AddHandler(PointerPressedEvent, new PointerEventHandler(OnSurfacePointerPressed), true);
        BuildDanmakuPalette();
        SyncDanmakuStyle();
        SettingPopup.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => ShowSettingColumn(more: false));
        DanmakuSettingPopup.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => ShowDanmakuAdvanced(false));

        Progress.SeekRequested += (_, seconds) => ViewModel?.SeekTo(seconds);
        VolumeSlider.ValueChanged += (_, value) => ViewModel?.SetVolume((int)Math.Round(value));
        DanmakuAreaSlider.ValueChanged += (_, value) => SetViewModel(vm => vm.DanmakuAreaIndex = (int)Math.Round(value));
        DanmakuOpacitySlider.ValueChanged += (_, value) => SetViewModel(vm => vm.DanmakuOpacity = (int)Math.Round(value));
        DanmakuFontSlider.ValueChanged += (_, value) => SetViewModel(vm => vm.DanmakuFontScale = (int)Math.Round(value));
        DanmakuSpeedSlider.ValueChanged += (_, value) => SetViewModel(vm => vm.DanmakuSpeedIndex = (int)Math.Round(value));
        AutoQualityPreferenceSlider.ValueChanged += (_, value) => SetViewModel(vm => vm.AutoQualityPreference = (int)Math.Round(value));
        PictureBrightnessSlider.ValueChanged += (_, value) => OnPictureSliderChanged(settings => settings.Brightness = (int)Math.Round(value));
        PictureContrastSlider.ValueChanged += (_, value) => OnPictureSliderChanged(settings => settings.Contrast = (int)Math.Round(value));
        PictureSaturationSlider.ValueChanged += (_, value) => OnPictureSliderChanged(settings => settings.Saturation = (int)Math.Round(value));
        _pictureSaveTimer = queue.CreateTimer();
        _pictureSaveTimer.IsRepeating = false;
        _pictureSaveTimer.Interval = PictureSaveDelay;
        _pictureSaveTimer.Tick += (_, _) => FlushPictureSettings();
        Loaded += (_, _) =>
        {
            PlaybackTuning.Changed += SyncPicture;
            PlaybackTuning.Changed += SyncPerformanceMode;
            SyncPicture();
            SyncPerformanceMode();
        };
        Unloaded += (_, _) =>
        {
            PlaybackTuning.Changed -= SyncPicture;
            PlaybackTuning.Changed -= SyncPerformanceMode;
            FlushPictureSettings();
        };

        PlayModeAuto.Checked += (_, _) => SetViewModel(vm => vm.AutoNext = true);
        PlayModePause.Checked += (_, _) => SetViewModel(vm => vm.AutoNext = false);
        foreach (var (panel, apply) in RadioGroups)
        {
            foreach (var radio in panel.Children.OfType<RadioButton>())
            {
                radio.Checked += (s, _) => SetViewModel(vm => apply(vm, int.Parse((string)((RadioButton)s).Tag)));
            }
        }
        foreach (var radio in PerformanceOptions.Children.OfType<RadioButton>())
        {
            radio.Checked += (s, _) =>
            {
                if (!_syncing)
                {
                    PlaybackTuning.SetPerformanceMode((string)((RadioButton)s).Tag);
                }
            };
        }

        BuildSpeedMenu();
        InitializeEpisodes();
    }

    public PlayerViewModel? ViewModel { get; private set; }

    /// <summary>Fullscreen button, double click on the video.</summary>
    public event EventHandler? FullScreenToggleRequested;

    /// <summary>Sends a danmaku of the sending bar; completes with true when it was accepted.</summary>
    internal Func<DanmakuDraft, Task<bool>>? DanmakuSender { get; set; }

    /// <summary>Raised when the control bar shows or hides.</summary>
    public event EventHandler<bool>? ControlsVisibilityChanged;

    public bool AreControlsVisible => _controlsVisible;

    /// <summary>Content of the subtitle popup.</summary>
    internal Subtitles.SubtitleMenu SubtitleMenu => SubtitleMenuView;

    /// <summary>True while a text box of the control bar has keyboard focus.</summary>
    public bool IsEditingText
    {
        get
        {
            var focused = XamlRoot is null ? null : FocusManager.GetFocusedElement(XamlRoot) as TextBox;
            return focused is not null && (focused == DanmakuInput || focused == TimeInput);
        }
    }

    private IEnumerable<(Panel Panel, Action<PlayerViewModel, int> Apply)> RadioGroups =>
    [
        (AspectOptions, (vm, v) => vm.AspectMode = v),
        (CodecOptions, (vm, v) => vm.CodecMode = v),
        (BalanceOptions, (vm, v) => vm.VolumeBalance = v),
    ];

    public void Initialize(PlayerViewModel viewModel)
    {
        ViewModel = viewModel;
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.ToastRequested += text => ShowToast(text);
        viewModel.QualityNoticeRequested += ShowQualityNotice;
        // Whether super resolution and frame interpolation are on offer follows the settings and the power source.
        Tuning.PlaybackTuning.Changed += SyncQuality;
        Tuning.PlaybackTuning.Changed += SyncFrameRate;
        Bindings.Update();
        SyncAll();
    }

    private void SetViewModel(Action<PlayerViewModel> apply)
    {
        if (!_syncing && ViewModel is { } vm)
        {
            apply(vm);
        }
    }

    #region View model sync

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerViewModel.IsPlaying):
                PlayButton.Tag = ViewModel!.IsPlaying ? "PlayerPause" : "PlayerPlay";
                SyncPausedIndicator();
                break;
            case nameof(PlayerViewModel.IsBuffering):
                SyncPausedIndicator();
                break;
            case nameof(PlayerViewModel.IsStalled):
            case nameof(PlayerViewModel.DownloadRate):
                SyncLoadingStatus();
                SyncPausedIndicator();
                break;
            case nameof(PlayerViewModel.IsVideoReady):
                SyncPausedIndicator();
                break;
            case nameof(PlayerViewModel.Position):
            case nameof(PlayerViewModel.Duration):
            case nameof(PlayerViewModel.Buffered):
                SyncTime();
                break;
            case nameof(PlayerViewModel.PartInfo):
                Progress.SetChapters(ViewModel!.PartInfo?.Chapters ?? []);
                break;
            case nameof(PlayerViewModel.Episodes):
            case nameof(PlayerViewModel.EpisodeIndex):
                SyncEpisodes();
                break;
            case nameof(PlayerViewModel.EpisodesReversed):
                SyncEpisodeOrder();
                break;
            case nameof(PlayerViewModel.Volume):
            case nameof(PlayerViewModel.IsMuted):
                SyncVolume();
                break;
            case nameof(PlayerViewModel.Speed):
                SyncSpeed();
                break;
            case nameof(PlayerViewModel.QualityQn):
            case nameof(PlayerViewModel.AutoQualityQn):
            case nameof(PlayerViewModel.Detail):
            case nameof(PlayerViewModel.IsPlayingLocalFile):
            case nameof(PlayerViewModel.LocalQuality):
            case nameof(PlayerViewModel.IsSuperResolutionMenuOn):
            case nameof(PlayerViewModel.SuperResolutionTarget):
            case nameof(PlayerViewModel.SuperResolutionSourceHeight):
            case nameof(PlayerViewModel.DisplayShortSide):
                SyncQuality();
                break;
            case nameof(PlayerViewModel.IsSwitchingSuperResolution):
            case nameof(PlayerViewModel.IsSwitchingFrameInterpolation):
                SyncLoadingStatus();
                SyncPausedIndicator();
                break;
            case nameof(PlayerViewModel.FrameRateChoice):
            case nameof(PlayerViewModel.FrameInterpolationSourceFps):
            case nameof(PlayerViewModel.IsFrameInterpolationEligible):
                SyncFrameRate();
                break;
            case nameof(PlayerViewModel.IsDanmakuEnabled):
                DanmakuSwitchIcon.Glyph = ViewModel!.IsDanmakuEnabled ? "PlayerDanmakuOn" : "PlayerDanmakuOff";
                break;
            case nameof(PlayerViewModel.IsFullScreen):
                FullScreenButton.Tag = ViewModel!.IsFullScreen ? "PlayerFullscreenExit" : "PlayerFullscreen";
                break;
            case nameof(PlayerViewModel.IsAspectLocked):
                AspectButton.Tag = ViewModel!.IsAspectLocked ? "PlayerAspectLock" : "PlayerAspectFree";
                break;
            case nameof(PlayerViewModel.DanmakuAreaIndex):
            case nameof(PlayerViewModel.DanmakuOpacity):
            case nameof(PlayerViewModel.DanmakuFontScale):
            case nameof(PlayerViewModel.DanmakuSpeedIndex):
                SyncDanmakuSettings();
                break;
            case nameof(PlayerViewModel.AutoNext):
            case nameof(PlayerViewModel.AspectMode):
            case nameof(PlayerViewModel.CodecMode):
            case nameof(PlayerViewModel.VolumeBalance):
            case nameof(PlayerViewModel.AutoQualityPreference):
                SyncSettingRadios();
                break;
        }
    }

    private void SyncAll()
    {
        var vm = ViewModel!;
        PlayButton.Tag = vm.IsPlaying ? "PlayerPause" : "PlayerPlay";
        DanmakuSwitchIcon.Glyph = vm.IsDanmakuEnabled ? "PlayerDanmakuOn" : "PlayerDanmakuOff";
        FullScreenButton.Tag = vm.IsFullScreen ? "PlayerFullscreenExit" : "PlayerFullscreen";
        AspectButton.Tag = vm.IsAspectLocked ? "PlayerAspectLock" : "PlayerAspectFree";
        SyncPausedIndicator();
        Progress.SetChapters(vm.PartInfo?.Chapters ?? []);
        SyncTime();
        SyncVolume();
        SyncSpeed();
        SyncQuality();
        SyncFrameRate();
        SyncDanmakuSettings();
        SyncSettingRadios();
        SyncEpisodes();
    }

    private void SyncTime()
    {
        var vm = ViewModel!;
        CurrentTimeText.Text = PlayerFormat.Time(vm.Position);
        DurationText.Text = PlayerFormat.Time(vm.Duration);
        Progress.Update(vm.Position, vm.Duration, vm.Buffered);
        ShadowPlayedScale.ScaleX = vm.Duration > 0 ? Math.Clamp(vm.Position / vm.Duration, 0, 1) : 0;
    }

    private void SyncVolume()
    {
        var vm = ViewModel!;
        var muted = vm.IsMuted || vm.Volume == 0;
        VolumeButton.Tag = muted ? "PlayerVolumeMuted" : "PlayerVolume";
        VolumeText.Text = (muted ? 0 : vm.Volume).ToString(System.Globalization.CultureInfo.InvariantCulture);
        VolumeSlider.Value = muted ? 0 : vm.Volume;
    }

    private void SyncSpeed()
    {
        var speed = ViewModel!.Speed;
        SpeedButton.Content = Math.Abs(speed - 1) < 0.001 ? "倍速" : PlayerFormat.Speed(speed);
        foreach (var item in SpeedList.Children.OfType<Button>())
        {
            item.Foreground = Math.Abs((double)item.Tag - speed) < 0.001
                ? (Brush)Resources["PlayerPrimaryBrush"]
                : new SolidColorBrush(Microsoft.UI.Colors.White);
        }
    }

    private void SyncDanmakuSettings()
    {
        var vm = ViewModel!;
        _syncing = true;
        DanmakuAreaSlider.Value = vm.DanmakuAreaIndex;
        DanmakuOpacitySlider.Value = vm.DanmakuOpacity;
        DanmakuFontSlider.Value = vm.DanmakuFontScale;
        DanmakuSpeedSlider.Value = vm.DanmakuSpeedIndex;
        _syncing = false;
        DanmakuAreaText.Text = $"{PlayerViewModel.DanmakuAreaSteps[vm.DanmakuAreaIndex]}%";
        DanmakuOpacityText.Text = $"{vm.DanmakuOpacity}%";
        DanmakuFontText.Text = $"{vm.DanmakuFontScale}%";
        DanmakuSpeedText.Text = PlayerViewModel.DanmakuSpeedNames[vm.DanmakuSpeedIndex];
    }

    /// <summary>Shows the saved picture adjustment in the sliders; also follows changes made in another player window or the settings page.</summary>
    private void SyncPicture()
    {
        var settings = PlaybackTuning.Settings;
        var syncing = _syncing;
        _syncing = true;
        PictureBrightnessSlider.Value = settings.Brightness;
        PictureContrastSlider.Value = settings.Contrast;
        PictureSaturationSlider.Value = settings.Saturation;
        _syncing = syncing;
        PictureBrightnessText.Text = FormatPicture(settings.Brightness);
        PictureContrastText.Text = FormatPicture(settings.Contrast);
        PictureSaturationText.Text = FormatPicture(settings.Saturation);
        PictureResetButton.Visibility = settings.Brightness != 0 || settings.Contrast != 0 || settings.Saturation != 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        static string FormatPicture(int value) => value > 0 ? $"+{value}" : value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Shows the 性能模式 in effect. A choice applies to the power source the computer runs on; while Windows' energy
    /// saver holds every player at 省电 there is nothing to choose.
    /// </summary>
    private void SyncPerformanceMode()
    {
        var energySaver = PlaybackTuning.IsEnergySaverOn;
        var mode = PlaybackTuning.PerformanceMode;
        var syncing = _syncing;
        _syncing = true;
        foreach (var radio in PerformanceOptions.Children.OfType<RadioButton>())
        {
            radio.IsChecked = (string)radio.Tag == mode;
            radio.IsEnabled = !energySaver;
        }
        _syncing = syncing;
        EnergySaverText.Visibility = energySaver ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Applies a slider change to every open player at once and writes the settings once the slider rests.</summary>
    private void OnPictureSliderChanged(Action<PlaybackSettings> apply)
    {
        if (_syncing)
        {
            return;
        }
        apply(PlaybackTuning.Settings);
        _pictureUnsaved = true;
        PlaybackTuning.NotifyChanged();
        _pictureSaveTimer.Stop();
        _pictureSaveTimer.Start();
    }

    private void FlushPictureSettings()
    {
        _pictureSaveTimer.Stop();
        if (_pictureUnsaved)
        {
            _pictureUnsaved = false;
            AppSettings.Current.Save();
        }
    }

    private void OnPictureResetClick(object sender, RoutedEventArgs e)
    {
        var settings = PlaybackTuning.Settings;
        settings.Brightness = settings.Contrast = settings.Saturation = 0;
        _pictureSaveTimer.Stop();
        _pictureUnsaved = false;
        PlaybackTuning.SaveAndApply();
    }

    private void SyncSettingRadios()
    {
        var vm = ViewModel!;
        _syncing = true;
        PlayModeAuto.IsChecked = vm.AutoNext;
        PlayModePause.IsChecked = !vm.AutoNext;
        Select(AspectOptions, vm.AspectMode);
        Select(CodecOptions, vm.CodecMode);
        Select(BalanceOptions, vm.VolumeBalance);
        AutoQualityPreferenceSlider.Value = vm.AutoQualityPreference;
        _syncing = false;

        static void Select(Panel panel, int value)
        {
            foreach (var radio in panel.Children.OfType<RadioButton>())
            {
                radio.IsChecked = (string)radio.Tag == value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }
    }

    #endregion

    #region Menus

    private void BuildSpeedMenu()
    {
        foreach (var speed in PlayerViewModel.SpeedMenu)
        {
            var item = new Button
            {
                Style = (Style)Resources["PlayerMenuItemStyle"],
                Width = 70,
                Padding = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                FontSize = 14,
                Content = PlayerFormat.Speed(speed),
                Tag = speed,
            };
            item.Click += (_, _) =>
            {
                ViewModel?.SetSpeed(speed);
                CloseAllPopups();
            };
            SpeedList.Children.Add(item);
        }
    }

    private void SyncQuality()
    {
        var vm = ViewModel!;
        QualityList.Children.Clear();
        var local = vm.IsPlayingLocalFile;
        var qualities = ListedQualities(vm);
        var isVip = vm.Detail?.IsVipUser == true;
        var autoTarget = qualities.FirstOrDefault(q => q.Qn == vm.AutoQualityQn);
        var current = local ? vm.LocalQuality : qualities.FirstOrDefault(q => q.Qn == vm.QualityQn);

        // The resolutions to enlarge to come first, highest on top like the qualities under them.
        var offered = Tuning.PlaybackTuning.SuperResolutionAdapter is not null;
        var listed = offered && vm.IsSuperResolutionMenuOn && vm.SuperResolutionSourceHeight != 0;
        var target = offered && vm.IsSuperResolutionMenuOn ? vm.SuperResolutionTarget : 0;
        if (listed)
        {
            var heights = Tuning.SuperResolutionLadder.Targets(vm.SuperResolutionSourceHeight, vm.DisplayShortSide);
            foreach (var height in heights.Reverse())
            {
                QualityList.Children.Add(CreateQualityItem($"{height}P（超分）", false, target == height, () => vm.SelectSuperResolution(height)));
            }
        }
        foreach (var quality in qualities)
        {
            QualityList.Children.Add(CreateQualityItem(quality.Description, quality.NeedVip, target == 0 && quality == current, () =>
            {
                if (quality.NeedVip && !isVip)
                {
                    return;
                }
                vm.SelectQuality(quality.Qn);
            }));
        }
        // A downloaded file has nothing for the automatic mode to choose from.
        if (!local)
        {
            var automatic = vm.QualityQn == 0 && target == 0;
            var autoLabel = automatic && autoTarget is not null ? $"自动({autoTarget.Description})" : "自动";
            QualityList.Children.Add(CreateQualityItem(autoLabel, false, automatic, () => vm.SelectQuality(0)));
        }
        if (listed)
        {
            QualityList.Children.Add(CreateQualityItem(
                "自动（超分）", false, target == Tuning.SuperResolutionLadder.NextTier, () => vm.SelectSuperResolution(Tuning.SuperResolutionLadder.NextTier)));
        }

        QualityButton.Content = target > 0 ? $"{target}P 超分"
            : target == Tuning.SuperResolutionLadder.NextTier ? "自动超分"
            : current is null ? "自动" : current.Description.Split(' ')[0];
        QualityHost.Visibility = !_miniLayout && qualities.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SyncSuperResolutionButton();
        SuperResolutionButton.IsChecked = vm.IsSuperResolutionMenuOn;
    }

    /// <summary>
    /// Shows the super resolution button next to the quality while it is offered, dimmed and with the reason in its
    /// tooltip while 省电 is in effect.
    /// </summary>
    private void SyncSuperResolutionButton()
    {
        SuperResolutionHost.Visibility = PlaybackTuning.IsSuperResolutionOffered ? QualityHost.Visibility : Visibility.Collapsed;
        var available = !PlaybackTuning.IsSavingPower;
        SuperResolutionButton.IsEnabled = available;
        SuperResolutionButton.IsHitTestVisible = available;
        BiliNative.App.Controls.BiliToolTip.SetText(SuperResolutionHost, available ? null : PowerSavingUnavailable);
    }

    /// <summary>The qualities the menu lists: those of the stream, or the one a downloaded file was saved in.</summary>
    private static IReadOnlyList<VideoQuality> ListedQualities(PlayerViewModel vm) =>
        vm.IsPlayingLocalFile ? (vm.LocalQuality is { } saved ? [saved] : []) : vm.Detail?.Qualities ?? [];

    private void OnSuperResolutionButtonClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
        {
            vm.IsSuperResolutionMenuOn = !vm.IsSuperResolutionMenuOn;
        }
    }

    /// <summary>
    /// The 插帧 button shows while frame interpolation is offered and the video may be raised to a frame rate:
    /// those its own rate is well below, highest on top, with 关 at the bottom. It is pink while the video is
    /// interpolated, and dimmed with the reason in its tooltip while 省电 is in effect.
    /// </summary>
    private void SyncFrameRate()
    {
        if (ViewModel is not { } vm)
        {
            return;
        }
        var fps = vm.FrameInterpolationSourceFps;
        var rates = PlaybackSettings.FrameRates.Where(r => fps > 0 && r >= fps * Tuning.FrameInterpolation.MinimumGain).ToArray();
        FrameRateHost.Visibility = PlaybackTuning.IsFrameInterpolationOffered && !_miniLayout && vm.IsFrameInterpolationEligible && rates.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        var available = !PlaybackTuning.IsSavingPower;
        FrameRateButton.IsEnabled = available;
        FrameRateButton.IsHitTestVisible = available;
        BiliNative.App.Controls.BiliToolTip.SetText(FrameRateHost, available ? null : PowerSavingUnavailable);
        if (!available || FrameRateHost.Visibility != Visibility.Visible)
        {
            foreach (var entry in _hoverPopups.Where(e => e.Popup == FrameRatePopup && e.Popup.Visibility == Visibility.Visible))
            {
                Close(entry);
            }
        }

        var target = vm.FrameRateTarget;
        FrameRateButton.IsChecked = target > 0;
        FrameRateList.Children.Clear();
        foreach (var rate in rates.Reverse())
        {
            FrameRateList.Children.Add(CreateFrameRateItem($"{rate}FPS", target == rate, () => vm.SelectFrameRate(rate)));
        }
        FrameRateList.Children.Add(CreateFrameRateItem("关", target == 0, () => vm.SelectFrameRate(0)));
    }

    /// <summary>The button opens the menu; what it shows follows the choice, not the click.</summary>
    private void OnFrameRateButtonClick(object sender, RoutedEventArgs e) =>
        FrameRateButton.IsChecked = ViewModel?.FrameRateTarget > 0;

    private Button CreateFrameRateItem(string text, bool selected, Action select)
    {
        var item = new Button
        {
            Style = (Style)Resources["PlayerMenuItemStyle"],
            Width = 70,
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            FontSize = 14,
            Content = text,
            Foreground = selected ? (Brush)Resources["PlayerPrimaryBrush"] : new SolidColorBrush(Microsoft.UI.Colors.White),
        };
        item.Click += (_, _) =>
        {
            select();
            CloseAllPopups();
        };
        return item;
    }

    /// <summary>
    /// The 插帧 menu unfolds upwards from the button: it fades in while it stretches from its bottom edge, entries
    /// and all.
    /// </summary>
    private void UnfoldFrameRateMenu()
    {
        var fade = new DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = TimeSpan.FromMilliseconds(120),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(fade, FrameRatePanel);
        Storyboard.SetTargetProperty(fade, nameof(Opacity));
        new Storyboard { Children = { fade } }.Begin();

        // The stretch runs on the panel's composition visual, which XAML does not know about: the text stays drawn
        // at full size and is only squeezed on screen. Stretched by a XAML scale animation, the text would be drawn
        // at the scale the animation starts from and blown up, as blocky glyphs until the animation ends.
        var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(FrameRatePanel);
        var compositor = visual.Compositor;
        visual.CenterPoint = new Vector3((float)(FrameRatePanel.ActualWidth / 2), (float)FrameRatePanel.ActualHeight, 0);
        var stretch = compositor.CreateVector3KeyFrameAnimation();
        stretch.InsertKeyFrame(0, new Vector3(1, 0.2f, 1));
        // Cubic ease-out.
        stretch.InsertKeyFrame(1, Vector3.One, compositor.CreateCubicBezierEasingFunction(new Vector2(0.33f, 1), new Vector2(0.68f, 1)));
        stretch.Duration = TimeSpan.FromMilliseconds(200);
        visual.StartAnimation("Scale", stretch);
    }

    private Button CreateQualityItem(string text, bool needVip, bool selected, Action select)
    {
        var content = new Grid();
        content.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 12,
            LineHeight = 15,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = selected ? (Brush)Resources["PlayerPrimaryBrush"] : new SolidColorBrush(Microsoft.UI.Colors.White),
        });
        if (needVip)
        {
            content.Children.Add(new Border
            {
                Height = 16,
                Padding = new Thickness(5, 0, 5, 0),
                CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Background = (Brush)Resources["PlayerVipBadgeBrush"],
                Child = new TextBlock
                {
                    Text = "大会员",
                    FontSize = 12,
                    LineHeight = 16,
                    LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                    Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                },
            });
        }
        var item = new Button
        {
            Style = (Style)Resources["PlayerMenuItemStyle"],
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = content,
        };
        item.Click += (_, _) =>
        {
            select();
            CloseAllPopups();
        };
        return item;
    }

    /// <summary>
    /// Opens <paramref name="popup"/> while the pointer is over <paramref name="host"/> (button, bridge and popup).
    /// <paramref name="setHostHovered"/> keeps the trigger in its hover look for the whole host, including the popup.
    /// </summary>
    /// <param name="pinOnTap">
    /// A tap on the trigger pins the popup open: it then stays until the trigger is tapped again, something outside
    /// is pressed, Esc, or another popup opens. For triggers whose tap has no other meaning.
    /// </param>
    private void RegisterHoverPopup(
        FrameworkElement host, UIElement popup, UIElement bridge, Action<bool> setHostHovered, bool pinOnTap = false, Func<bool>? canOpen = null,
        TimeSpan? closeDelay = null)
    {
        var entry = new HoverPopup(host, popup, bridge, setHostHovered, DispatcherQueue.GetForCurrentThread().CreateTimer());
        _hoverPopups.Add(entry);
        // Leaving the host closes the popup only after a short delay, which coming back cancels.
        entry.CloseTimer.IsRepeating = false;
        entry.CloseTimer.Interval = closeDelay ?? PopupCloseDelay;
        entry.CloseTimer.Tick += (_, _) =>
        {
            if (!entry.Hovered && !entry.Pinned)
            {
                Close(entry);
            }
        };
        host.PointerEntered += (_, _) =>
        {
            entry.Hovered = true;
            entry.CloseTimer.Stop();
            if (canOpen?.Invoke() == false)
            {
                return;
            }
            setHostHovered(true);
            if (popup.Visibility == Visibility.Visible || (_miniLayout && popup != VolumePopup))
            {
                return;
            }
            CloseAllPopups(except: popup);
            OpenPopup(popup, bridge);
        };
        host.PointerExited += (_, _) =>
        {
            entry.Hovered = false;
            if (entry.Pinned)
            {
                return;
            }
            if (popup.Visibility == Visibility.Visible)
            {
                entry.CloseTimer.Start();
            }
            else
            {
                setHostHovered(false);
            }
        };
        if (pinOnTap)
        {
            host.AddHandler(TappedEvent, new TappedEventHandler((_, e) =>
            {
                // Taps inside the popup belong to its content; fast repeats of a tap on the trigger count once.
                var now = Environment.TickCount64;
                if (IsWithin(e.OriginalSource as DependencyObject, popup, host)
                    || IsWithin(e.OriginalSource as DependencyObject, bridge, host)
                    || now - entry.ToggledAt < PopupToggleInterval
                    || (_miniLayout && popup != VolumePopup)
                    || canOpen?.Invoke() == false)
                {
                    return;
                }
                entry.ToggledAt = now;
                if (entry.Pinned)
                {
                    Close(entry);
                    UnpinnedPopupClosed();
                    return;
                }
                entry.Pinned = true;
                entry.CloseTimer.Stop();
                _hideTimer.Stop();
                if (popup.Visibility != Visibility.Visible)
                {
                    CloseAllPopups(except: popup);
                    OpenPopup(popup, bridge);
                }
            }), true);
        }
    }

    /// <summary>True when <paramref name="element"/> is <paramref name="ancestor"/> or inside it, looking no further up than <paramref name="root"/>.</summary>
    private static bool IsWithin(DependencyObject? element, DependencyObject ancestor, DependencyObject? root = null)
    {
        while (element is not null)
        {
            if (ReferenceEquals(element, ancestor))
            {
                return true;
            }
            if (ReferenceEquals(element, root))
            {
                return false;
            }
            element = VisualTreeHelper.GetParent(element);
        }
        return false;
    }

    private static void Close(HoverPopup entry)
    {
        entry.Pinned = false;
        entry.CloseTimer.Stop();
        entry.Popup.Visibility = Visibility.Collapsed;
        entry.Bridge.Visibility = Visibility.Collapsed;
        if (!entry.Hovered)
        {
            entry.SetHostHovered(false);
        }
    }

    private bool HasPinnedPopup
    {
        get
        {
            foreach (var entry in _hoverPopups)
            {
                if (entry.Pinned)
                {
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>A pinned popup kept the control bar up; once it is gone the bar hides on its usual schedule.</summary>
    private void UnpinnedPopupClosed()
    {
        if (!KeepVisible)
        {
            RestartHideTimer(3000);
        }
    }

    /// <summary>Esc: closes the pinned popup and the episode panel, if there are any.</summary>
    public bool ClosePinnedPopup()
    {
        var closed = CloseEpisodePanel();
        foreach (var entry in _hoverPopups)
        {
            if (entry.Pinned)
            {
                Close(entry);
                closed = true;
            }
        }
        if (closed)
        {
            UnpinnedPopupClosed();
        }
        return closed;
    }

    /// <summary>
    /// A press anywhere outside a pinned popup and its trigger closes it. A press on the picture closes the episode
    /// panel, and the tap it makes then does not pause.
    /// </summary>
    private void OnSurfacePointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        var closed = _episodePanelDismissTap = _episodePanelOpen
            && !IsWithin(source, EpisodePanel) && !IsWithin(source, ControlWrap) && CloseEpisodePanel();
        foreach (var entry in _hoverPopups)
        {
            if (entry.Pinned && !IsWithin(e.OriginalSource as DependencyObject, entry.Host))
            {
                Close(entry);
                closed = true;
            }
        }
        if (closed)
        {
            UnpinnedPopupClosed();
        }
    }

    /// <summary>A popup of the control bar that opens while the pointer is over its host.</summary>
    private sealed class HoverPopup(FrameworkElement host, UIElement popup, UIElement bridge, Action<bool> setHostHovered, DispatcherQueueTimer closeTimer)
    {
        public FrameworkElement Host => host;

        public UIElement Popup => popup;

        public UIElement Bridge => bridge;

        public Action<bool> SetHostHovered => setHostHovered;

        public DispatcherQueueTimer CloseTimer => closeTimer;

        /// <summary>The pointer is over the host: trigger, bridge or popup.</summary>
        public bool Hovered { get; set; }

        public bool Pinned { get; set; }

        /// <summary>Tick count of the last pin or unpin by a tap.</summary>
        public long ToggledAt { get; set; } = long.MinValue / 2;
    }

    /// <summary>Holds a popup trigger button in PointerOver while the pointer is elsewhere in its host.</summary>
    private static Action<bool> KeepPointerOver(Control button)
        => hovered => VisualStateManager.GoToState(button, hovered ? "PointerOver" : "Normal", true);

    /// <summary>Shows a popup above its button, shifted horizontally to stay inside the video area.</summary>
    private void OpenPopup(UIElement popup, UIElement bridge)
    {
        popup.Visibility = Visibility.Visible;
        bridge.Visibility = Visibility.Visible;
        ClampPopup(popup);
        if (popup == FrameRatePopup)
        {
            UnfoldFrameRateMenu();
        }
    }

    private void ClampPopup(UIElement popup)
    {
        if (popup.RenderTransform is not TranslateTransform shift)
        {
            shift = new TranslateTransform();
            popup.RenderTransform = shift;
        }
        popup.UpdateLayout();
        var element = (FrameworkElement)popup;
        var bounds = element.TransformToVisual(Surface).TransformBounds(new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));
        var left = bounds.X - shift.X;
        const double edge = 8;
        var target = Math.Clamp(left, edge, Math.Max(edge, Surface.ActualWidth - element.ActualWidth - edge));
        shift.X = target - left;
        // The bridge follows the popup, so the way from the trigger into a shifted popup stays covered.
        foreach (var entry in _hoverPopups)
        {
            if (entry.Popup == popup)
            {
                if (entry.Bridge.RenderTransform is not TranslateTransform bridgeShift)
                {
                    bridgeShift = new TranslateTransform();
                    entry.Bridge.RenderTransform = bridgeShift;
                }
                bridgeShift.X = shift.X;
            }
        }
    }

    /// <param name="keepPinned">Leave a pinned popup open.</param>
    public void CloseAllPopups(UIElement? except = null, bool keepPinned = false)
    {
        foreach (var entry in _hoverPopups)
        {
            if (entry.Popup != except && entry.Popup.Visibility == Visibility.Visible && !(keepPinned && entry.Pinned))
            {
                Close(entry);
            }
        }
    }

    private void ShowSettingColumn(bool more)
    {
        SettingMain.Visibility = more ? Visibility.Collapsed : Visibility.Visible;
        SettingMore.Visibility = more ? Visibility.Visible : Visibility.Collapsed;
        if (SettingPopup.Visibility == Visibility.Visible)
        {
            ClampPopup(SettingPopup);
        }
    }

    private void ShowDanmakuAdvanced(bool advanced)
    {
        DanmakuSettingMain.Visibility = advanced ? Visibility.Collapsed : Visibility.Visible;
        DanmakuSettingAdvanced.Visibility = advanced ? Visibility.Visible : Visibility.Collapsed;
        DanmakuSettingPopup.Width = advanced ? 266 : 320;
        if (DanmakuSettingPopup.Visibility == Visibility.Visible)
        {
            ClampPopup(DanmakuSettingPopup);
        }
    }

    private void OnMoreSettingsTapped(object sender, TappedRoutedEventArgs e) => ShowSettingColumn(more: true);

    private void OnDanmakuAdvancedTapped(object sender, TappedRoutedEventArgs e) => ShowDanmakuAdvanced(true);

    private void OnDanmakuAdvancedBackTapped(object sender, TappedRoutedEventArgs e) => ShowDanmakuAdvanced(false);

    #endregion

    #region Layout

    /// <summary>Applies the screen_mini control set and the danmaku bar form for the current video area size.</summary>
    public void ApplyLayout(bool miniLayout, double videoWidth)
    {
        if (_miniLayout != miniLayout)
        {
            _miniLayout = miniLayout;
            CloseAllPopups();
            CloseEpisodePanel();
            CollapseDanmakuInput();
            ControlLayer.OpacityTransition.Duration = TimeSpan.FromSeconds(miniLayout ? 0.25 : 0.2);
            Progress.IsCompact = miniLayout;

            var full = miniLayout ? Visibility.Collapsed : Visibility.Visible;
            PlayButton.Visibility = full;
            DanmakuSettingHost.Visibility = full;
            InputBar.Visibility = full;
            DanmakuStyleHost.Visibility = full;
            QualityHost.Visibility = miniLayout || ViewModel is not { } vm || ListedQualities(vm).Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            SyncSuperResolutionButton();
            SyncFrameRate();
            SpeedHost.Visibility = full;
            EpisodeHost.Visibility = miniLayout || ViewModel?.Episodes is null ? Visibility.Collapsed : Visibility.Visible;
            SubtitleHost.Visibility = full;
            SettingHost.Visibility = full;
            FullScreenButton.Visibility = full;
            AspectButton.Visibility = miniLayout ? Visibility.Visible : Visibility.Collapsed;
            ControlMask.Visibility = full;

            var size = miniLayout ? 28.0 : 22.0;
            foreach (var button in new[] { VolumeButton, AspectButton })
            {
                button.Width = miniLayout ? 28 : 36;
                button.Height = size;
            }
            VolumeHost.Height = size;
            UpdateAutoHide();
        }

        if (!_danmakuExpanded)
        {
            var fullBar = !miniLayout && videoWidth > FullDanmakuBarMinWidth;
            InputBar.Width = fullBar ? 392 : 114;
            InputHint.Visibility = fullBar ? Visibility.Collapsed : Visibility.Visible;
            DanmakuInput.Visibility = fullBar ? Visibility.Visible : Visibility.Collapsed;
            DanmakuSendButton.Visibility = fullBar ? Visibility.Visible : Visibility.Collapsed;
            InputBar.Background = new SolidColorBrush(ColorHelperArgb(0x4D));
        }
    }

    private bool IsFullDanmakuBar => InputBar.Width >= 392 && !_danmakuExpanded;

    private static Windows.UI.Color ColorHelperArgb(byte alpha) => Windows.UI.Color.FromArgb(alpha, 0xFF, 0xFF, 0xFF);

    #endregion

    #region Auto hide

    /// <summary>Window focus: in the mini layout the control bar stays visible while the window is active.</summary>
    public void SetWindowActive(bool active)
    {
        _windowActive = active;
        UpdateAutoHide();
    }

    /// <summary>Shows the control bar for <paramref name="milliseconds"/>, then hides it unless something keeps it.</summary>
    public void Flash(int milliseconds)
    {
        ShowControls();
        RestartHideTimer(milliseconds);
    }

    /// <summary>Pointer moved over the video (also reported for the non-client drag strip of the mini layout).</summary>
    public void OnPointerActivity(double y)
    {
        ShowControls();
        if (_pointerOverControls)
        {
            _hideTimer.Stop();
            return;
        }
        var height = Surface.ActualHeight;
        var middleThird = height > 0 && y > height / 3 && y < height * 2 / 3;
        RestartHideTimer(middleThird ? 1000 : 3000);
    }

    /// <summary>Pointer left the video area.</summary>
    public void OnPointerLeft()
    {
        _hideTimer.Stop();
        _pointerOverControls = false;
        HideIfIdle();
    }

    private void RestartHideTimer(int milliseconds)
    {
        _hideTimer.Stop();
        _hideTimer.Interval = TimeSpan.FromMilliseconds(milliseconds);
        _hideTimer.Start();
    }

    private bool KeepVisible =>
        _pointerOverControls
        || Progress.IsActive
        || IsEditingText
        || HasPinnedPopup
        || _episodePanelOpen
        || (_miniLayout && _windowActive);

    private void UpdateAutoHide()
    {
        if (KeepVisible)
        {
            ShowControls();
            _hideTimer.Stop();
        }
        else if (_miniLayout)
        {
            HideIfIdle();
        }
    }

    private void HideIfIdle()
    {
        if (!KeepVisible)
        {
            HideControls();
        }
    }

    private void ShowControls()
    {
        if (_controlsVisible)
        {
            return;
        }
        _controlsVisible = true;
        ControlLayer.Opacity = 1;
        ControlLayer.IsHitTestVisible = true;
        ShadowProgress.Opacity = 0;
        PlaceOsd();
        ControlsVisibilityChanged?.Invoke(this, true);
    }

    private void HideControls()
    {
        if (!_controlsVisible)
        {
            return;
        }
        _controlsVisible = false;
        CloseAllPopups();
        ControlLayer.Opacity = 0;
        ControlLayer.IsHitTestVisible = false;
        ShadowProgress.Opacity = _miniLayout ? 0 : 1;
        PlaceOsd();
        ControlsVisibilityChanged?.Invoke(this, false);
    }

    private void OnSurfacePointerMoved(object sender, PointerRoutedEventArgs e)
        => OnPointerActivity(e.GetCurrentPoint(Surface).Position.Y);

    private void OnSurfacePointerExited(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Surface).Position;
        if (point.X <= 0 || point.Y <= 0 || point.X >= Surface.ActualWidth || point.Y >= Surface.ActualHeight)
        {
            OnPointerLeft();
        }
    }

    private void OnControlPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _pointerOverControls = true;
        _controlLeaveTimer.Stop();
        _hideTimer.Stop();
        ShowControls();
    }

    private void OnControlPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _pointerOverControls = false;
        _controlLeaveTimer.Start();
        RestartHideTimer(3000);
    }

    #endregion

    #region Playback hint (OSD)

    /// <summary>
    /// Shows <paramref name="text"/> in the hint over the video, with an optional icon, progress (0..1) and detail
    /// line. Repeated calls reuse the hint and restart its timer; a persistent hint stays until <see cref="HideOsd"/>.
    /// </summary>
    private void ShowOsd(string text, string? glyph = null, double? progress = null, string? detail = null, bool persistent = false)
    {
        OsdText.Text = text;
        OsdIcon.Glyph = glyph;
        OsdIcon.Visibility = glyph is null ? Visibility.Collapsed : Visibility.Visible;
        OsdProgress.Visibility = progress is null ? Visibility.Collapsed : Visibility.Visible;
        OsdProgressScale.ScaleX = Math.Clamp(progress ?? 0, 0, 1);
        OsdDetail.Text = detail ?? string.Empty;
        OsdDetail.Visibility = detail is null ? Visibility.Collapsed : Visibility.Visible;
        PlaceOsd();
        Osd.Opacity = 1;
        _osdTimer.Stop();
        _osdPersistent = persistent;
        if (!persistent)
        {
            _osdTimer.Start();
        }
    }

    /// <summary>Clears a persistent hint (the held-key speed-up ended).</summary>
    public void HideOsd()
    {
        _osdPersistent = false;
        _osdTimer.Stop();
        _seekTotal = 0;
        Osd.Opacity = 0;
    }

    /// <summary>
    /// Keeps the hint's bottom edge 15% of the video height above the bottom, and clear of the control bar while
    /// the bar shows.
    /// </summary>
    private void PlaceOsd()
    {
        var bottom = Surface.ActualHeight * OsdBottomRatio;
        if (_controlsVisible)
        {
            bottom = Math.Max(bottom, ControlWrap.ActualHeight + OsdControlBarGap);
        }
        Osd.Margin = new Thickness(0, 0, 0, Math.Round(bottom));
    }

    /// <summary>← / →: 「快进 N 秒」 / 「快退 N 秒」, summing presses while the hint is up, with the position bar.</summary>
    public void ShowSeekOsd(double delta)
    {
        if (ViewModel is not { } vm || _osdPersistent)
        {
            return;
        }
        _seekTotal = Osd.Opacity > 0 && Math.Sign(_seekTotal) == Math.Sign(delta) ? _seekTotal + delta : delta;
        var seconds = (int)Math.Abs(Math.Round(_seekTotal));
        ShowOsd(
            _seekTotal >= 0 ? $"快进 {seconds} 秒" : $"快退 {seconds} 秒",
            progress: vm.Duration > 0 ? vm.Position / vm.Duration : 0,
            detail: $"{PlayerFormat.Time(vm.Position)} / {PlayerFormat.Time(vm.Duration)}");
    }

    /// <summary>↑ / ↓ / M: 「音量：N%」 or 「静音」.</summary>
    public void ShowVolumeOsd()
    {
        if (ViewModel is not { } vm)
        {
            return;
        }
        var muted = vm.IsMuted || vm.Volume == 0;
        ShowOsd(muted ? "静音" : $"音量：{vm.Volume}%", muted ? "PlayerVolumeMuted" : "PlayerVolume");
    }

    /// <summary>Shift + ← / → and Shift + 1 / 2: 「Nx播放」.</summary>
    public void ShowSpeedOsd()
    {
        if (ViewModel is { } vm)
        {
            ShowOsd(PlayerFormat.Speed(vm.Speed) + "播放");
        }
    }

    /// <summary>
    /// Plays or pauses on the user's request (Space, the media key, a tap on the picture, the play button). The
    /// paused indicator shows the new state, so a hint still on screen from before goes away.
    /// </summary>
    public void TogglePlayback()
    {
        if (ViewModel is not { } vm)
        {
            return;
        }
        vm.TogglePlay();
        HideOsd();
    }

    /// <summary>Holding →: 「Nx 倍速播放中」 until the key is released.</summary>
    public void ShowHoldSpeedOsd(double speed) => ShowOsd(PlayerFormat.Speed(speed) + " 倍速播放中", persistent: true);

    #endregion

    #region Loading status

    /// <summary>
    /// 「正在加载」 with the download rate under it while playback stands still; the ring only spins while it shows.
    /// </summary>
    private void SyncLoadingStatus()
    {
        var vm = ViewModel!;
        // A change of renderer for super resolution or frame interpolation holds the picture too, with nothing being downloaded.
        var switching = vm.IsSwitchingSuperResolution || vm.IsSwitchingFrameInterpolation;
        var shown = vm.IsStalled || switching;
        LoadingStatus.Opacity = shown ? 1 : 0;
        LoadingRing.IsActive = shown;
        LoadingText.Text = vm.IsSwitchingFrameInterpolation ? "正在切换插帧" : vm.IsSwitchingSuperResolution ? "正在切换超分" : "正在加载";
        if (switching)
        {
            LoadingRate.Text = " ";
        }
        else if (vm.IsStalled)
        {
            // The line keeps its place while the rate is unknown, so the status does not change height.
            LoadingRate.Text = vm.DownloadRate < 0 ? " " : PlaybackStallIndicator.FormatRate(vm.DownloadRate);
        }
    }

    #endregion

    #region Paused indicator

    /// <summary>Height of the paused indicator as a share of the shorter video side, and its bounds.</summary>
    private const double PausedIndicatorRatio = 0.1;
    private const double PausedIndicatorMinSize = 36;
    private const double PausedIndicatorMaxSize = 84;
    private static readonly Vector3 PausedIndicatorHiddenScale = new(0.85f, 0.85f, 1);

    /// <summary>Shown while a loaded picture is paused; buffering shows its own status in the same place.</summary>
    private void SyncPausedIndicator()
    {
        var shown = ViewModel is { IsVideoReady: true, IsPlaying: false, IsBuffering: false, IsStalled: false };
        PausedIndicator.Opacity = shown ? 1 : 0;
        PausedIndicator.Scale = shown ? Vector3.One : PausedIndicatorHiddenScale;
    }

    /// <summary>Sizes the indicator to the video; the layout centres it.</summary>
    private void PlacePausedIndicator()
    {
        var height = Surface.ActualHeight;
        var size = Math.Round(Math.Clamp(Math.Min(Surface.ActualWidth, height) * PausedIndicatorRatio,
            PausedIndicatorMinSize, PausedIndicatorMaxSize));
        var width = Math.Round(size * PausedMark.AspectRatio);
        PausedIndicator.Width = width;
        PausedIndicator.Height = size;
        PausedIndicator.CenterPoint = new Vector3((float)(width / 2), (float)(size / 2), 0);
    }

    #endregion

    #region Toast

    private const float ToastSlide = 12;

    /// <summary>Shows the hint at the top centre of the video for <paramref name="duration"/> (default 2 s).</summary>
    public void ShowToast(string text, TimeSpan? duration = null)
    {
        ToastText.Text = text;
        Toast.Margin = new Thickness(12, ToastTop(), 12, 0);
        Toast.Opacity = 1;
        Toast.Translation = Vector3.Zero;
        _toastTimer.Stop();
        _toastTimer.Interval = duration ?? DefaultToastDuration;
        _toastTimer.Start();
    }

    private void HideToast()
    {
        Toast.Opacity = 0;
        Toast.Translation = new Vector3(0, -ToastSlide, 0);
    }

    /// <summary>Below the top edge; in the mini layout, below the drag strip.</summary>
    private double ToastTop() => _miniLayout ? 60 : 16;

    private static readonly TimeSpan QualityNoticeDuration = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Shows the quality notice at the bottom left, or hides it for null. A lasting notice stays until the next
    /// one; any other fades after 3 s.
    /// </summary>
    private void ShowQualityNotice(QualityNotice? notice)
    {
        _qualityNoticeTimer.Stop();
        if (notice is null)
        {
            QualityNotice.Opacity = 0;
            return;
        }
        QualityNoticeText.Text = notice.Text;
        QualityNoticeName.Text = notice.Quality ?? string.Empty;
        QualityNotice.Opacity = 1;
        if (!notice.Lasting)
        {
            _qualityNoticeTimer.Start();
        }
    }

    #endregion

    #region Input

    /// <summary>
    /// A tap on the picture toggles playback only once it can no longer become a double tap: pausing on the first
    /// tap of a double tap and resuming on the second leaves an audible gap. The wait is capped below the system
    /// double-click time, which is longer than a deliberate double tap needs.
    /// </summary>
    private static readonly TimeSpan SurfaceTapDelayCap = TimeSpan.FromMilliseconds(300);

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _surfaceTapTimer;

    /// <summary>The pending tap has already toggled playback, so a double tap that still follows undoes it.</summary>
    private bool _surfaceTapApplied;

    private void OnSurfaceTapped(object sender, TappedRoutedEventArgs e)
    {
        if (_miniLayout || _episodePanelDismissTap)
        {
            _episodePanelDismissTap = false;
            return;
        }
        if (_surfaceTapTimer is null)
        {
            _surfaceTapTimer = DispatcherQueue.CreateTimer();
            _surfaceTapTimer.IsRepeating = false;
            _surfaceTapTimer.Tick += (_, _) =>
            {
                _surfaceTapApplied = true;
                TogglePlayback();
            };
        }
        var doubleClick = TimeSpan.FromMilliseconds(new Windows.UI.ViewManagement.UISettings().DoubleClickTime);
        _surfaceTapApplied = false;
        _surfaceTapTimer.Interval = doubleClick < SurfaceTapDelayCap ? doubleClick : SurfaceTapDelayCap;
        _surfaceTapTimer.Start();
    }

    private void OnSurfaceDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        _surfaceTapTimer?.Stop();
        if (_surfaceTapApplied && !_miniLayout)
        {
            TogglePlayback();
        }
        _surfaceTapApplied = false;
        FullScreenToggleRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnControlTapped(object sender, TappedRoutedEventArgs e) => e.Handled = true;

    private void OnControlDoubleTapped(object sender, DoubleTappedRoutedEventArgs e) => e.Handled = true;

    private void OnPlayClick(object sender, RoutedEventArgs e) => TogglePlayback();

    private void OnVolumeClick(object sender, RoutedEventArgs e) => ViewModel?.ToggleMute();

    private void OnFullScreenClick(object sender, RoutedEventArgs e) => FullScreenToggleRequested?.Invoke(this, EventArgs.Empty);

    private void OnAspectClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
        {
            vm.IsAspectLocked = !vm.IsAspectLocked;
        }
    }

    private void OnDanmakuSwitchClick(object sender, RoutedEventArgs e) => ViewModel?.ToggleDanmaku();

    private void OnTimeTapped(object sender, TappedRoutedEventArgs e)
    {
        if (TimeInput.Visibility == Visibility.Visible || ViewModel is not { Duration: > 0 } vm)
        {
            return;
        }
        TimeText.Visibility = Visibility.Collapsed;
        TimeInput.Visibility = Visibility.Visible;
        TimeInput.Text = PlayerFormat.Time(vm.Position);
        TimeInput.Focus(FocusState.Programmatic);
        TimeInput.SelectAll();
    }

    private void OnTimeInputKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            if (PlayerFormat.ParseTime(TimeInput.Text) is { } seconds)
            {
                ViewModel?.SeekTo(seconds);
            }
            EndTimeEdit();
            e.Handled = true;
        }
        else if (e.Key == Windows.System.VirtualKey.Escape)
        {
            EndTimeEdit();
            e.Handled = true;
        }
    }

    private void OnTimeInputLostFocus(object sender, RoutedEventArgs e) => EndTimeEdit();

    private void EndTimeEdit()
    {
        TimeInput.Visibility = Visibility.Collapsed;
        TimeText.Visibility = Visibility.Visible;
        FocusReturnRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Raised when a text box of the control bar gives keyboard focus back.</summary>
    public event EventHandler? FocusReturnRequested;

    private void OnInputBarPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (!IsFullDanmakuBar && !_danmakuExpanded)
        {
            InputBar.Background = new SolidColorBrush(ColorHelperArgb(0x80));
        }
    }

    private void OnInputBarPointerExited(object sender, PointerRoutedEventArgs e)
        => InputBar.Background = new SolidColorBrush(ColorHelperArgb(0x4D));

    private void OnInputBarTapped(object sender, TappedRoutedEventArgs e)
    {
        if (IsFullDanmakuBar)
        {
            DanmakuInput.Focus(FocusState.Pointer);
            return;
        }
        ExpandDanmakuInput();
    }

    /// <summary>Enter key: focuses the danmaku input (expanding the mini bar first).</summary>
    public void FocusDanmakuInput()
    {
        if (_miniLayout)
        {
            return;
        }
        if (!IsFullDanmakuBar)
        {
            ExpandDanmakuInput();
        }
        else
        {
            DanmakuInput.Focus(FocusState.Programmatic);
        }
        Flash(3000);
    }

    private void ExpandDanmakuInput()
    {
        if (_danmakuExpanded)
        {
            return;
        }
        _danmakuExpanded = true;
        InputBar.Background = new SolidColorBrush(ColorHelperArgb(0x4D));
        RightGroup.Visibility = Visibility.Collapsed;
        MiddleGroup.MaxWidth = double.PositiveInfinity;
        DanmakuRoot.HorizontalAlignment = HorizontalAlignment.Stretch;
        InputBar.Width = double.NaN;
        InputHint.Visibility = Visibility.Collapsed;
        DanmakuInput.Visibility = Visibility.Visible;
        DanmakuCloseButton.Visibility = Visibility.Visible;
        DanmakuSendButton.Visibility = Visibility.Visible;
        DanmakuInput.Focus(FocusState.Programmatic);
    }

    private void CollapseDanmakuInput()
    {
        if (!_danmakuExpanded)
        {
            return;
        }
        _danmakuExpanded = false;
        RightGroup.Visibility = Visibility.Visible;
        MiddleGroup.MaxWidth = 506;
        DanmakuRoot.HorizontalAlignment = HorizontalAlignment.Center;
        DanmakuCloseButton.Visibility = Visibility.Collapsed;
        DanmakuInput.Text = string.Empty;
        ApplyLayout(_miniLayout, Surface.ActualWidth);
    }

    private void OnDanmakuCloseClick(object sender, RoutedEventArgs e)
    {
        CollapseDanmakuInput();
        FocusReturnRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnDanmakuInputLostFocus(object sender, RoutedEventArgs e)
    {
        if (_danmakuExpanded && string.IsNullOrEmpty(DanmakuInput.Text))
        {
            CollapseDanmakuInput();
        }
        UpdateAutoHide();
        if (!KeepVisible)
        {
            // The focused input held the control bar; from here it hides on its usual schedule.
            RestartHideTimer(3000);
        }
    }

    private void OnDanmakuInputKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            SendDanmaku();
            e.Handled = true;
        }
        else if (e.Key == Windows.System.VirtualKey.Escape)
        {
            DanmakuInput.Text = string.Empty;
            CollapseDanmakuInput();
            FocusReturnRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }
    }

    private void OnDanmakuSendClick(object sender, RoutedEventArgs e) => SendDanmaku();

    /// <summary>
    /// Sends the typed danmaku in the chosen style. The bar takes no second send while one is running; an accepted
    /// danmaku clears the input, a refused one leaves the text for another try.
    /// </summary>
    private async void SendDanmaku()
    {
        if (_danmakuSending || DanmakuSender is not { } send)
        {
            return;
        }
        _danmakuSending = true;
        // Read-only rather than disabled: a disabled text box would give up the keyboard focus.
        DanmakuInput.IsReadOnly = true;
        DanmakuSendButton.IsEnabled = false;
        DanmakuSendButton.Opacity = 0.5;
        bool sent;
        try
        {
            sent = await send(new DanmakuDraft(DanmakuInput.Text, _danmakuColor, _danmakuFontSize, _danmakuMode));
        }
        finally
        {
            _danmakuSending = false;
            DanmakuInput.IsReadOnly = false;
            DanmakuSendButton.IsEnabled = true;
            DanmakuSendButton.Opacity = 1;
        }
        if (!sent)
        {
            return;
        }
        DanmakuInput.Text = string.Empty;
        CollapseDanmakuInput();
        FocusReturnRequested?.Invoke(this, EventArgs.Empty);
    }

    // A tap inside the style popup is not a tap on the input bar under its host.
    private void OnDanmakuStylePopupTapped(object sender, TappedRoutedEventArgs e) => e.Handled = true;

    private void OnDanmakuSizeClick(object sender, RoutedEventArgs e)
    {
        _danmakuFontSize = int.Parse((string)((FrameworkElement)sender).Tag, System.Globalization.CultureInfo.InvariantCulture);
        SyncDanmakuStyle();
    }

    private void OnDanmakuModeClick(object sender, RoutedEventArgs e)
    {
        _danmakuMode = (BiliNative.Network.Models.DanmakuMode)int.Parse((string)((FrameworkElement)sender).Tag, System.Globalization.CultureInfo.InvariantCulture);
        SyncDanmakuStyle();
    }

    private void BuildDanmakuPalette()
    {
        const int perRow = 7;
        StackPanel? row = null;
        foreach (var rgb in DanmakuDraft.Palette)
        {
            if (row is null || row.Children.Count == perRow)
            {
                row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                DanmakuPalette.Children.Add(row);
            }
            var swatch = new Button
            {
                Style = (Style)Application.Current.Resources["BiliBareButtonStyle"],
                Width = 20,
                Height = 20,
                IsTabStop = false,
                AllowFocusOnInteraction = false,
                Tag = rgb,
                Content = new Border
                {
                    Width = 20,
                    Height = 20,
                    CornerRadius = new CornerRadius(2),
                    BorderThickness = new Thickness(2),
                    Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)),
                },
            };
            swatch.Click += (_, _) =>
            {
                _danmakuColor = rgb;
                SyncDanmakuStyle();
            };
            row.Children.Add(swatch);
        }
    }

    /// <summary>Marks the chosen size, mode and color in the style popup.</summary>
    private void SyncDanmakuStyle()
    {
        var primary = (Brush)Resources["PlayerPrimaryBrush"];
        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        var none = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Mark(DanmakuSizeOptions, _danmakuFontSize);
        Mark(DanmakuModeOptions, (int)_danmakuMode);
        foreach (var row in DanmakuPalette.Children.OfType<StackPanel>())
        {
            foreach (var swatch in row.Children.OfType<Button>())
            {
                // The chosen swatch is ringed in white; the white one, which that would not show on, in the primary color.
                var rgb = (int)swatch.Tag;
                ((Border)swatch.Content).BorderBrush = rgb != _danmakuColor ? none : rgb == 0xFFFFFF ? primary : white;
            }
        }

        void Mark(Panel options, int value)
        {
            foreach (var option in options.Children.OfType<Button>())
            {
                var selected = int.Parse((string)option.Tag, System.Globalization.CultureInfo.InvariantCulture) == value;
                option.Foreground = selected ? primary : white;
                option.BorderBrush = selected ? primary : none;
            }
        }
    }

    #endregion
}
