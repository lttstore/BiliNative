using System.Collections.ObjectModel;
using BiliNative.App.Services;
using BiliNative.Network;
using CommunityToolkit.Mvvm.ComponentModel;
using VideoRelation = BiliNative.Network.Models.VideoRelation;

namespace BiliNative.App.Player;

public enum PlayerPanelTab
{
    Intro,
    Comments,
}

public enum PlayerToolbarItem
{
    Like,
    Coin,
    Favorite,
}

/// <summary>State of the player window: loaded content, playback controls, settings and window modes.</summary>
public sealed partial class PlayerViewModel : ObservableObject
{
    /// <summary>Speed menu entries, top to bottom.</summary>
    public static readonly double[] SpeedMenu = [2.0, 1.5, 1.25, 1.0, 0.75, 0.5];

    /// <summary>Shift + Left/Right walks these.</summary>
    private static readonly double[] SpeedSteps = [0.5, 0.75, 1.0, 1.25, 1.5, 1.75, 2.0];

    /// <summary>Danmaku display area steps (percent of the video height).</summary>
    public static readonly int[] DanmakuAreaSteps = [10, 25, 50, 75, 100];

    public static readonly string[] DanmakuSpeedNames = ["极慢", "较慢", "适中", "较快", "极快"];

    private readonly List<HistoryEntry> _history = [];

    /// <summary>A stop in the window's history: a video, or the space of a user opened from one.</summary>
    private readonly record struct HistoryEntry(PlayerLaunchRequest? Video, long SpaceMid = 0);
    private int _historyIndex = -1;
    private long _lastHistoryMove;
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _commentsCts;
    private int _commentPage;

    /// <summary>Comments published during this load of the list, which later pages may return again.</summary>
    private readonly HashSet<long> _postedCommentIds = [];
    private CancellationTokenSource? _relationCts;

    public PlayerViewModel(IPlayerDetailSource source)
    {
        Source = source;
        AccountService.Changed += () => _ = RefreshRelationAsync();
    }

    public IPlayerDetailSource Source { get; set; }

    /// <summary>Raised for the transient hint shown above the control bar.</summary>
    public event Action<string>? ToastRequested;

    /// <summary>Raised to show the notice of a quality switch at the bottom left of the video, or with null to hide it.</summary>
    public event Action<QualityNotice?>? QualityNoticeRequested;

    #region Content

    [ObservableProperty]
    public partial PlayerLaunchRequest? Request { get; private set; }

    [ObservableProperty]
    public partial VideoDetail? Detail { get; private set; }

    [ObservableProperty]
    public partial string Title { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string? Cover { get; private set; }

    /// <summary>Cid of the part being shown.</summary>
    [ObservableProperty]
    public partial long CurrentCid { get; private set; }

    /// <summary>
    /// What the 选集 lists offer: the videos of the collection the video belongs to, or its parts; null for a
    /// single video. Kept while another entry of the same list loads.
    /// </summary>
    [ObservableProperty]
    public partial EpisodeList? Episodes { get; private set; }

    /// <summary>Position of the video being played in <see cref="Episodes"/>; -1 when there is no list.</summary>
    [ObservableProperty]
    public partial int EpisodeIndex { get; private set; } = -1;

    /// <summary>
    /// The 选集 lists show <see cref="Episodes"/> last to first. Only the lists change: the numbers, the next entry
    /// to play and 上一集/下一集 keep the order of the collection. Back to first to last with another list.
    /// </summary>
    [ObservableProperty]
    public partial bool EpisodesReversed { get; set; }

    partial void OnEpisodesChanged(EpisodeList? value) => EpisodesReversed = false;

    partial void OnDetailChanged(VideoDetail? value)
    {
        if (value is not null)
        {
            var list = EpisodeList.From(value);
            if (list is null || !list.HasSameEntries(Episodes))
            {
                Episodes = list;
            }
        }
        else if (Episodes is { } list && !list.Entries.Any(e => e.Bvid == Request?.Bvid))
        {
            Episodes = null;
        }
        UpdateEpisodeIndex();
    }

    partial void OnCurrentCidChanged(long value) => UpdateEpisodeIndex();

    private void UpdateEpisodeIndex() => EpisodeIndex = Episodes?.IndexOf(Detail?.Bvid ?? Request?.Bvid, CurrentCid) ?? -1;

    public ObservableCollection<RelatedVideo> Related { get; } = [];

    public ObservableCollection<VideoComment> Comments { get; } = [];

    [ObservableProperty]
    public partial long CommentTotal { get; private set; }

    [ObservableProperty]
    public partial CommentSort CommentSort { get; private set; } = CommentSort.Hot;

    [ObservableProperty]
    public partial bool HasMoreComments { get; private set; }

    [ObservableProperty]
    public partial bool CanGoBack { get; private set; }

    [ObservableProperty]
    public partial bool CanGoForward { get; private set; }

    #endregion

    #region Playback

    [ObservableProperty]
    public partial bool IsPlaying { get; set; }

    [ObservableProperty]
    public partial double Position { get; set; }

    [ObservableProperty]
    public partial double Duration { get; set; }

    [ObservableProperty]
    public partial double Buffered { get; set; }

    /// <summary>0..100.</summary>
    [ObservableProperty]
    public partial int Volume { get; set; } = 100;

    [ObservableProperty]
    public partial bool IsMuted { get; set; }

    [ObservableProperty]
    public partial double Speed { get; set; } = 1.0;

    /// <summary>Selected quality number; 0 means automatic.</summary>
    [ObservableProperty]
    public partial int QualityQn { get; set; }

    /// <summary>Quality the automatic mode currently plays; 0 when it is not in charge.</summary>
    [ObservableProperty]
    public partial int AutoQualityQn { get; set; }

    /// <summary>A downloaded file is being played: it has the one quality it was saved in.</summary>
    [ObservableProperty]
    public partial bool IsPlayingLocalFile { get; set; }

    /// <summary>
    /// The quality the downloaded file being played was saved in, named from its download record or, without one,
    /// from the size of its first frame; null until that is known, and for a file without a picture.
    /// </summary>
    [ObservableProperty]
    public partial VideoQuality? LocalQuality { get; set; }

    /// <summary>
    /// The player's super resolution button is on: the quality menu lists the resolutions to enlarge to. Kept in
    /// the settings. Turning it off ends super resolution but keeps <see cref="SuperResolutionChoice"/>, which
    /// turning it on again takes up at once, so the button also compares the picture with and without.
    /// </summary>
    [ObservableProperty]
    public partial bool IsSuperResolutionMenuOn { get; set; } = AppSettings.Current.Playback.SuperResolutionMenu;

    partial void OnIsSuperResolutionMenuOnChanged(bool value)
    {
        AppSettings.Current.Playback.SuperResolutionMenu = value;
        AppSettings.Current.Save();
        if (value && FrameRateChoice != 0)
        {
            // The two do not run together: the one chosen last wins, and frame interpolation is not kept for later.
            var shown = Tuning.PlaybackTuning.IsFrameInterpolationOffered;
            FrameRateChoice = 0;
            if (shown)
            {
                ShowToast("插帧与超分不能同时使用，已关闭插帧");
            }
        }
        if (!value)
        {
            SuperResolutionTarget = 0;
        }
        else if (SuperResolutionChoice != 0 && CarriedSuperResolution(SuperResolutionSourceHeight) is not 0 and var target)
        {
            SuperResolutionTarget = target;
            if (!IsPlayingLocalFile)
            {
                QualityQn = target > 0 ? SuperResolutionSourceQn : 0;
            }
        }
    }

    /// <summary>
    /// What was last chosen in the quality menu: a height to enlarge to, <see cref="Tuning.SuperResolutionLadder.NextTier"/>
    /// for 自动（超分）, 0 for a quality as it is. Carried from video to video and kept in the settings.
    /// </summary>
    public int SuperResolutionChoice
    {
        get => AppSettings.Current.Playback.SuperResolutionChoice;
        private set
        {
            if (AppSettings.Current.Playback.SuperResolutionChoice != value)
            {
                AppSettings.Current.Playback.SuperResolutionChoice = value;
                AppSettings.Current.Save();
            }
        }
    }

    /// <summary>
    /// What <see cref="SuperResolutionChoice"/> comes to for a picture named after <paramref name="height"/>: the
    /// chosen height or the nearest one offered below it, or 0 while super resolution is off or not offered.
    /// </summary>
    public int CarriedSuperResolution(int height) =>
        height == 0 || !IsSuperResolutionMenuOn || Tuning.PlaybackTuning.SuperResolutionAdapter is null ? 0
        : SuperResolutionChoice is > 0 and var chosen ? Tuning.SuperResolutionLadder.Nearest(chosen, height, DisplayShortSide)
        : SuperResolutionChoice;

    /// <summary>
    /// What <see cref="SuperResolutionChoice"/> comes to for the video being played, in the same terms: a video
    /// may not offer the height that was chosen, or none at all.
    /// </summary>
    [ObservableProperty]
    public partial int SuperResolutionTarget { get; set; }

    /// <summary>
    /// The best quality of the current video that can be played, when super resolution is offered for it; 0 when
    /// it is not (4K and HDR videos) and for a downloaded file, which has the one quality it was saved in.
    /// </summary>
    [ObservableProperty]
    public partial int SuperResolutionSourceQn { get; set; }

    /// <summary>
    /// The height the picture to enlarge is named after: that of <see cref="SuperResolutionSourceQn"/>, or of a
    /// downloaded file once its first frame is there; 0 while super resolution is not offered.
    /// </summary>
    [ObservableProperty]
    public partial int SuperResolutionSourceHeight { get; set; }

    /// <summary>The shorter side of the display the window is on, in pixels: no resolution above it is offered.</summary>
    [ObservableProperty]
    public partial int DisplayShortSide { get; set; } = int.MaxValue;

    /// <summary>The picture stands still while the renderer changes for super resolution.</summary>
    [ObservableProperty]
    public partial bool IsSwitchingSuperResolution { get; set; }

    /// <summary>
    /// The frame rate chosen with the 插帧 button, 60 or 120, or 0 for none. Carried from video to video and kept
    /// in the settings.
    /// </summary>
    [ObservableProperty]
    public partial int FrameRateChoice { get; set; } = AppSettings.Current.Playback.FrameInterpolationChoice;

    partial void OnFrameRateChoiceChanged(int value)
    {
        AppSettings.Current.Playback.FrameInterpolationChoice = value;
        AppSettings.Current.Save();
    }

    /// <summary>The frame rate of the video being played, 0 while it is not known.</summary>
    [ObservableProperty]
    public partial double FrameInterpolationSourceFps { get; set; }

    /// <summary>Whether the video being played may be interpolated: not one of 4K or HDR.</summary>
    [ObservableProperty]
    public partial bool IsFrameInterpolationEligible { get; set; } = true;

    /// <summary>The picture stands still while the renderer changes for frame interpolation.</summary>
    [ObservableProperty]
    public partial bool IsSwitchingFrameInterpolation { get; set; }

    /// <summary>
    /// The frame rate to interpolate the video being played to with <see cref="FrameRateChoice"/>: 0 when there is
    /// none, the video may not be interpolated or already plays at about that rate.
    /// </summary>
    public int FrameRateTarget =>
        FrameRateChoice > 0 && IsFrameInterpolationEligible && FrameInterpolationSourceFps > 0 &&
        FrameRateChoice >= FrameInterpolationSourceFps * Tuning.FrameInterpolation.MinimumGain && Tuning.PlaybackTuning.IsFrameInterpolationOffered &&
        !Tuning.PlaybackTuning.IsSavingPower
            ? FrameRateChoice
            : 0;

    /// <summary>
    /// 插帧 to <paramref name="fps"/>, or 0 to end it. Super resolution does not run with it: choosing a frame rate
    /// turns its button off, which keeps the resolution chosen for it.
    /// </summary>
    public void SelectFrameRate(int fps)
    {
        if (fps > 0 && IsSuperResolutionMenuOn)
        {
            IsSuperResolutionMenuOn = false;
            ShowToast("插帧与超分不能同时使用，已关闭超分");
        }
        FrameRateChoice = fps;
    }

    /// <summary>
    /// A quality of the video as it is, or 0 for 自动. A downloaded file has its one quality, so the quality chosen
    /// for streams stays as it is.
    /// </summary>
    public void SelectQuality(int qn)
    {
        // With the button off the menu lists no resolutions to enlarge to: the one kept for it is not replaced.
        if (IsSuperResolutionMenuOn)
        {
            SuperResolutionChoice = 0;
        }
        SuperResolutionTarget = 0;
        if (!IsPlayingLocalFile)
        {
            QualityQn = qn;
        }
    }

    /// <summary>
    /// Super resolution to <paramref name="target"/>: a height, which plays the best quality there is, or
    /// <see cref="Tuning.SuperResolutionLadder.NextTier"/>, which leaves the quality to the automatic mode.
    /// </summary>
    public void SelectSuperResolution(int target)
    {
        SuperResolutionChoice = target;
        SuperResolutionTarget = target;
        if (!IsPlayingLocalFile)
        {
            QualityQn = target > 0 ? SuperResolutionSourceQn : 0;
        }
    }

    /// <summary>Ends super resolution where it does not work; the quality being played stays.</summary>
    public void DropSuperResolution()
    {
        SuperResolutionChoice = 0;
        SuperResolutionTarget = 0;
    }

    /// <summary>What the automatic quality favours: 0 = frame rate first … 4 = resolution first. Kept in the settings.</summary>
    [ObservableProperty]
    public partial int AutoQualityPreference { get; set; } = AppSettings.Current.Playback.AutoQualityPreference;

    partial void OnAutoQualityPreferenceChanged(int value)
    {
        AppSettings.Current.Playback.AutoQualityPreference = value;
        AppSettings.Current.Save();
    }

    [ObservableProperty]
    public partial bool IsDanmakuEnabled { get; set; } = true;

    /// <summary>Playback is waiting for data (start-up or a stall).</summary>
    [ObservableProperty]
    public partial bool IsBuffering { get; set; }

    /// <summary>
    /// Playback of a video that has shown its first frame stands still although it is meant to run; the
    /// 「正在加载」 status shows.
    /// </summary>
    [ObservableProperty]
    public partial bool IsStalled { get; set; }

    /// <summary>Download rate in bytes per second while <see cref="IsStalled"/>; negative when unknown.</summary>
    [ObservableProperty]
    public partial double DownloadRate { get; set; } = -1;

    /// <summary>
    /// Chapters and danmaku mask of the current part; null until they are known, and when they cannot be read.
    /// </summary>
    [ObservableProperty]
    public partial BiliNative.Network.Models.PlayerInfo? PartInfo { get; private set; }

    /// <summary>The user whose space shows over the video; 0 while the video shows.</summary>
    [ObservableProperty]
    public partial long SpaceMid { get; private set; }

    /// <summary>The first video frame is on screen; the cover can go away.</summary>
    [ObservableProperty]
    public partial bool IsVideoReady { get; set; }

    /// <summary>Raised when the user seeks; the playback engine performs the seek.</summary>
    public event Action<double>? SeekRequested;

    /// <summary>
    /// Raised when the part has played to its end, before the engine loops it or opens the next part.
    /// </summary>
    public event Action? PlaybackEnded;

    public void NotifyPlaybackEnded() => PlaybackEnded?.Invoke();

    private IReadOnlyList<VideoQuality>? _playQualities;

    /// <summary>Replaces the quality list with the qualities the play URL actually offers.</summary>
    public void ApplyQualities(IReadOnlyList<VideoQuality> qualities)
    {
        // The play URL can arrive before the detail; the list is kept for the detail that follows.
        _playQualities = qualities;
        if (Detail is { } detail)
        {
            Detail = detail with { Qualities = qualities };
        }
    }

    #endregion

    #region Playback settings

    [ObservableProperty]
    public partial bool IsMirrored { get; set; }

    [ObservableProperty]
    public partial bool LoopSingle { get; set; }

    [ObservableProperty]
    public partial bool LoopList { get; set; }

    /// <summary>播放方式: true = 自动切集, false = 播完暂停.</summary>
    [ObservableProperty]
    public partial bool AutoNext { get; set; } = true;

    /// <summary>视频比例: 0 自动, 1 4:3, 2 16:9.</summary>
    [ObservableProperty]
    public partial int AspectMode { get; set; }

    /// <summary>播放策略: 0 默认, 1 AV1, 2 HEVC, 3 AVC.</summary>
    [ObservableProperty]
    public partial int CodecMode { get; set; }

    /// <summary>
    /// 音量均衡: <see cref="PlaybackSettings.VolumeBalanceStandard"/> 标准, <see cref="PlaybackSettings.VolumeBalanceHighDynamic"/>
    /// 高动态, <see cref="PlaybackSettings.VolumeBalanceOff"/> 关闭. Kept in the settings.
    /// </summary>
    [ObservableProperty]
    public partial int VolumeBalance { get; set; } = AppSettings.Current.Playback.VolumeBalance;

    partial void OnVolumeBalanceChanged(int value)
    {
        AppSettings.Current.Playback.VolumeBalance = value;
        AppSettings.Current.Save();
    }

    [ObservableProperty]
    public partial bool HideBlackBorder { get; set; }

    [ObservableProperty]
    public partial bool LightOff { get; set; }

    [ObservableProperty]
    public partial bool HighEnergyBar { get; set; } = true;

    [ObservableProperty]
    public partial bool HoldRightToSpeed { get; set; } = true;

    #endregion

    #region Danmaku settings

    // Every setting of the danmaku settings panel is kept in the settings and carried into the next launch.
    private static DanmakuSettings DanmakuPrefs => AppSettings.Current.Danmaku;

    [ObservableProperty]
    public partial bool BlockScroll { get; set; } = DanmakuPrefs.BlockScroll;

    partial void OnBlockScrollChanged(bool value) => KeepDanmaku(s => s.BlockScroll = value);

    [ObservableProperty]
    public partial bool BlockTopBottom { get; set; } = DanmakuPrefs.BlockTopBottom;

    partial void OnBlockTopBottomChanged(bool value) => KeepDanmaku(s => s.BlockTopBottom = value);

    [ObservableProperty]
    public partial bool BlockColor { get; set; } = DanmakuPrefs.BlockColor;

    partial void OnBlockColorChanged(bool value) => KeepDanmaku(s => s.BlockColor = value);

    [ObservableProperty]
    public partial bool BlockAdvanced { get; set; } = DanmakuPrefs.BlockAdvanced;

    partial void OnBlockAdvancedChanged(bool value) => KeepDanmaku(s => s.BlockAdvanced = value);

    [ObservableProperty]
    public partial bool DanmakuScaleWithScreen { get; set; } = DanmakuPrefs.ScaleWithScreen;

    partial void OnDanmakuScaleWithScreenChanged(bool value) => KeepDanmaku(s => s.ScaleWithScreen = value);

    [ObservableProperty]
    public partial bool DanmakuAvoidSubtitle { get; set; } = DanmakuPrefs.AvoidSubtitle;

    partial void OnDanmakuAvoidSubtitleChanged(bool value) => KeepDanmaku(s => s.AvoidSubtitle = value);

    [ObservableProperty]
    public partial bool DanmakuSmartShield { get; set; } = DanmakuPrefs.SmartShield;

    partial void OnDanmakuSmartShieldChanged(bool value) => KeepDanmaku(s => s.SmartShield = value);

    /// <summary>Index into <see cref="DanmakuAreaSteps"/>.</summary>
    [ObservableProperty]
    public partial int DanmakuAreaIndex { get; set; } = DanmakuPrefs.AreaIndex;

    partial void OnDanmakuAreaIndexChanged(int value) => KeepDanmaku(s => s.AreaIndex = value, slider: true);

    /// <summary>10..100 percent.</summary>
    [ObservableProperty]
    public partial int DanmakuOpacity { get; set; } = DanmakuPrefs.Opacity;

    partial void OnDanmakuOpacityChanged(int value) => KeepDanmaku(s => s.Opacity = value, slider: true);

    /// <summary>50..170 percent.</summary>
    [ObservableProperty]
    public partial int DanmakuFontScale { get; set; } = DanmakuPrefs.FontScale;

    partial void OnDanmakuFontScaleChanged(int value) => KeepDanmaku(s => s.FontScale = value, slider: true);

    /// <summary>Index into <see cref="DanmakuSpeedNames"/>.</summary>
    [ObservableProperty]
    public partial int DanmakuSpeedIndex { get; set; } = DanmakuPrefs.SpeedIndex;

    partial void OnDanmakuSpeedIndexChanged(int value) => KeepDanmaku(s => s.SpeedIndex = value, slider: true);

    /// <summary>
    /// Writes a danmaku setting to the settings file. A slider changes its value with every move of the pointer, so
    /// its saves wait for the drag to settle.
    /// </summary>
    private static void KeepDanmaku(Action<DanmakuSettings> apply, bool slider = false)
    {
        apply(DanmakuPrefs);
        if (slider)
        {
            AppSettings.Current.SaveSoon();
        }
        else
        {
            AppSettings.Current.Save();
        }
    }

    /// <summary>Raised with the part's cid when the server accepted a danmaku the account sent from this window.</summary>
    public event Action<long, BiliNative.Network.Models.DanmakuItem>? DanmakuSent;

    public void NotifyDanmakuSent(long cid, BiliNative.Network.Models.DanmakuItem item) => DanmakuSent?.Invoke(cid, item);

    #endregion

    #region Window modes

    [ObservableProperty]
    public partial bool IsPinned { get; set; }

    [ObservableProperty]
    public partial bool IsMiniMode { get; set; }

    [ObservableProperty]
    public partial bool IsFullScreen { get; set; }

    /// <summary>User intent for the right panel; the window size decides whether it can show.</summary>
    [ObservableProperty]
    public partial bool IsPanelOpen { get; set; } = true;

    [ObservableProperty]
    public partial PlayerPanelTab PanelTab { get; set; }

    [ObservableProperty]
    public partial bool IsAspectLocked { get; set; }

    #endregion

    #region Toolbar

    [ObservableProperty]
    public partial bool IsLiked { get; set; }

    /// <summary>Coins the account has given the current video.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCoined))]
    public partial int CoinsGiven { get; set; }

    public bool IsCoined => CoinsGiven > 0;

    [ObservableProperty]
    public partial bool IsFavorited { get; set; }

    [ObservableProperty]
    public partial bool IsFollowing { get; set; }

    [ObservableProperty]
    public partial long LikeCount { get; set; }

    [ObservableProperty]
    public partial long CoinCount { get; set; }

    [ObservableProperty]
    public partial long FavoriteCount { get; set; }

    [ObservableProperty]
    public partial long OwnerFans { get; set; }

    /// <summary>Coins one account may give the current video: 2 for an original work, 1 for a reprint.</summary>
    public int MaxCoins => Detail?.Copyright == 2 ? 1 : 2;

    /// <summary>
    /// Raised for the feedback animation of a toolbar item, once its new state and count are set: a like the moment
    /// it is given, coins and a favorite when the server accepted them.
    /// </summary>
    public event Action<PlayerToolbarItem>? ToolbarFeedbackRequested;

    public void RequestToolbarFeedback(PlayerToolbarItem item) => ToolbarFeedbackRequested?.Invoke(item);

    /// <summary>Raised for the feedback animation of a one-key triple, once the three states and counts are set.</summary>
    public event Action? TripleFeedbackRequested;

    public void RequestTripleFeedback() => TripleFeedbackRequested?.Invoke();

    /// <summary>Raised for the outcome of following the uploader, which the panel shows next to the follow button.</summary>
    public event Action<FollowFeedback>? FollowFeedbackRequested;

    /// <summary>Shows the outcome of following next to the follow button, or in the toast while that is out of view.</summary>
    public void ShowFollowFeedback(string text, bool isFailure)
    {
        var feedback = new FollowFeedback(text, isFailure);
        FollowFeedbackRequested?.Invoke(feedback);
        if (!feedback.IsShown)
        {
            ShowToast(text);
        }
    }

    /// <summary>
    /// Loads what the account has done with the current video. Logged out, or before the details arrive, the
    /// toolbar shows nothing done.
    /// </summary>
    public async Task RefreshRelationAsync()
    {
        _relationCts?.Cancel();
        var cts = _relationCts = new CancellationTokenSource();
        if (Detail is not { } detail || !AccountService.IsLoggedIn)
        {
            ApplyRelation(new VideoRelation(false, 0, false, false));
            return;
        }
        try
        {
            var relation = await App.Bili.Interaction.GetRelationAsync(detail.Aid, cts.Token);
            if (!cts.IsCancellationRequested && Detail?.Aid == detail.Aid)
            {
                ApplyRelation(relation);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is BiliApiException or HttpRequestException)
        {
            AppLog.Write("player", $"relation of av{detail.Aid} failed: {ex.Message}");
        }
    }

    private void ApplyRelation(VideoRelation relation)
    {
        IsLiked = relation.IsLiked;
        CoinsGiven = relation.CoinCount;
        IsFavorited = relation.IsFavorited;
        IsFollowing = relation.IsFollowingOwner;
    }

    #endregion

    #region Loading

    /// <summary>Opens <paramref name="request"/> as a new history entry.</summary>
    public void Open(PlayerLaunchRequest request)
    {
        if (_historyIndex < _history.Count - 1)
        {
            _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
        }
        if (_history.Count > 0 && _history[^1].Video is { } last && last.Bvid == request.Bvid && last.Cid == request.Cid)
        {
            _history[^1] = new HistoryEntry(request);
        }
        else
        {
            _history.Add(new HistoryEntry(request));
        }
        _historyIndex = _history.Count - 1;
        UpdateHistoryState();
        // Another video opens on its intro; another part of the same video keeps the tab in view.
        if (Request?.Bvid != request.Bvid)
        {
            PanelTab = PlayerPanelTab.Intro;
        }
        _ = LoadAsync(request);
        SpaceMid = 0;
    }

    /// <summary>
    /// Shows the space of the user <paramref name="mid"/> over the video as a new history entry. The video stays
    /// loaded; going back in the history returns to it where it was left.
    /// </summary>
    public void OpenSpace(long mid)
    {
        if (mid <= 0 || SpaceMid == mid)
        {
            return;
        }
        if (_historyIndex < _history.Count - 1)
        {
            _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
        }
        _history.Add(new HistoryEntry(null, mid));
        _historyIndex = _history.Count - 1;
        UpdateHistoryState();
        SpaceMid = mid;
    }

    /// <summary>History back/forward inside the player window, throttled to one move per second.</summary>
    public void MoveHistory(int delta)
    {
        var target = _historyIndex + delta;
        if (target < 0 || target >= _history.Count)
        {
            ToastRequested?.Invoke(delta < 0 ? "历史，没有前一个" : "历史，没有后一个");
            return;
        }
        var now = Environment.TickCount64;
        if (now - _lastHistoryMove < 1000)
        {
            return;
        }
        _lastHistoryMove = now;
        _historyIndex = target;
        UpdateHistoryState();
        if (_history[target].Video is { } video)
        {
            // The video under a space page is still loaded and goes on from where it was left.
            if (!ReferenceEquals(video, Request))
            {
                _ = LoadAsync(video);
            }
            SpaceMid = 0;
        }
        else
        {
            SpaceMid = _history[target].SpaceMid;
        }
    }

    private void UpdateHistoryState()
    {
        CanGoBack = _historyIndex > 0;
        CanGoForward = _historyIndex >= 0 && _historyIndex < _history.Count - 1;
    }

    private async Task LoadAsync(PlayerLaunchRequest request)
    {
        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var token = _loadCts.Token;

        Request = request;
        Detail = null;
        PartInfo = null;
        _playQualities = null;
        Title = request.Title ?? string.Empty;
        Cover = request.Cover;
        CurrentCid = request.Cid;
        IsPlaying = false;
        IsVideoReady = false;
        IsBuffering = false;
        IsStalled = false;
        Position = 0;
        Buffered = 0;
        Duration = 0;
        _relationCts?.Cancel();
        ApplyRelation(new VideoRelation(false, 0, false, false));
        LikeCount = CoinCount = FavoriteCount = OwnerFans = 0;
        Related.Clear();
        Comments.Clear();
        CommentTotal = 0;
        HasMoreComments = false;

        try
        {
            var detail = await Source.GetDetailAsync(request, token);
            if (token.IsCancellationRequested)
            {
                return;
            }
            LikeCount = detail.Stat.Like;
            CoinCount = detail.Stat.Coin;
            FavoriteCount = detail.Stat.Favorite;
            OwnerFans = detail.Owner.Fans;
            Detail = _playQualities is { } qualities ? detail with { Qualities = qualities } : detail;
            Title = detail.Title;
            Cover ??= detail.Cover;
            var part = detail.Parts.FirstOrDefault(p => p.Cid == request.Cid) ?? detail.Parts.FirstOrDefault();
            CurrentCid = part?.Cid ?? request.Cid;
            Duration = part?.DurationSeconds ?? 0;
            _ = LoadPartInfoAsync(detail.Aid, CurrentCid, token);
            _ = RefreshRelationAsync();
            CommentTotal = detail.Stat.Reply;
            if (QualityQn != 0 && detail.Qualities.All(q => q.Qn != QualityQn))
            {
                QualityQn = 0;
            }

            var related = await Source.GetRelatedAsync(detail.Bvid, token);
            if (token.IsCancellationRequested)
            {
                return;
            }
            foreach (var item in related)
            {
                Related.Add(item);
            }
            await ReloadCommentsAsync();
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Reads the chapters and the danmaku mask of the part; the video plays the same without them.</summary>
    private async Task LoadPartInfoAsync(long aid, long cid, CancellationToken token)
    {
        if (aid <= 0 || cid <= 0)
        {
            return;
        }
        try
        {
            var info = await Source.GetPlayerInfoAsync(aid, cid, token);
            if (!token.IsCancellationRequested && CurrentCid == cid)
            {
                PartInfo = info;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is BiliApiException or HttpRequestException)
        {
            AppLog.Write("player", $"player info of {aid}/{cid} failed: {ex.Message}");
        }
    }

    public Task SetCommentSortAsync(CommentSort sort)
    {
        if (CommentSort == sort)
        {
            return Task.CompletedTask;
        }
        CommentSort = sort;
        return ReloadCommentsAsync();
    }

    private Task ReloadCommentsAsync()
    {
        Comments.Clear();
        _commentPage = 0;
        _postedCommentIds.Clear();
        HasMoreComments = true;
        return LoadMoreCommentsAsync();
    }

    public async Task LoadMoreCommentsAsync()
    {
        if (Detail is not { } detail || !HasMoreComments)
        {
            return;
        }
        _commentsCts?.Cancel();
        _commentsCts = new CancellationTokenSource();
        var token = _commentsCts.Token;
        try
        {
            var page = await Source.GetCommentsAsync(detail.Aid, CommentSort, _commentPage + 1, token);
            if (token.IsCancellationRequested)
            {
                return;
            }
            _commentPage++;
            foreach (var item in page.Items)
            {
                if (!_postedCommentIds.Contains(item.Id))
                {
                    Comments.Add(item);
                }
            }
            CommentTotal = page.Total;
            HasMoreComments = page.HasMore;
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Puts a comment the account has just published at the top of the list.</summary>
    public void AddPostedComment(VideoComment comment)
    {
        _postedCommentIds.Add(comment.Id);
        Comments.Insert(0, comment);
        CommentTotal++;
    }

    /// <summary>Counts a reply the account has just published.</summary>
    public void CountPostedReply() => CommentTotal++;

    /// <summary>One page of the replies under the comment <paramref name="rootId"/> of the current video.</summary>
    public Task<ReplyPage> LoadRepliesAsync(long rootId, int page) =>
        Source.GetRepliesAsync(Detail!.Aid, rootId, page, CancellationToken.None);

    /// <summary>
    /// Loader of the conversation <paramref name="reply"/> belongs to: each call returns the next page, oldest reply
    /// first.
    /// </summary>
    public Func<int, Task<ReplyPage>> CreateDialogLoader(VideoComment reply)
    {
        var aid = Detail!.Aid;
        long? next = null;
        return async _ =>
        {
            var page = await Source.GetDialogAsync(aid, reply.RootId, reply.DialogId, next, CancellationToken.None);
            next = page.NextMinFloor;
            return new ReplyPage(page.Items.Count, page.Items, next is not null);
        };
    }

    #endregion

    #region Commands

    public void ShowToast(string text) => ToastRequested?.Invoke(text);

    public void ShowQualityNotice(QualityNotice? notice) => QualityNoticeRequested?.Invoke(notice);

    /// <summary>Reloads the current entry in place (panel menu 「重新加载」).</summary>
    public void Reload()
    {
        if (Request is { } request)
        {
            _ = LoadAsync(request);
        }
    }

    public void TogglePlay() => IsPlaying = !IsPlaying;

    public void SeekTo(double seconds)
    {
        Position = Math.Clamp(seconds, 0, Math.Max(Duration, 0));
        SeekRequested?.Invoke(Position);
    }

    public void SeekBy(double delta) => SeekTo(Position + delta);

    /// <summary>Arrow up/down volume step: 10, or 5 below 20, or 2 below 10.</summary>
    public void StepVolume(bool up)
    {
        var current = IsMuted ? 0 : Volume;
        int step = up
            ? current < 10 ? 2 : current < 20 ? 5 : 10
            : current <= 10 ? 2 : current <= 20 ? 5 : 10;
        SetVolume(current + (up ? step : -step));
    }

    /// <summary>
    /// Opens the previous or next episode: the adjacent part of a multi-part video, and past its first or last part
    /// the adjacent video of its collection. Nothing happens past the ends.
    /// </summary>
    public void MoveEpisode(int delta)
    {
        if (AdjacentEpisode(delta) is { } request)
        {
            Open(request);
        }
    }

    /// <summary>Whether <see cref="MoveEpisode"/> has an episode to open.</summary>
    public bool CanMoveEpisode(int delta) => AdjacentEpisode(delta) is not null;

    private PlayerLaunchRequest? AdjacentEpisode(int delta)
    {
        if (Detail is not { } detail)
        {
            return null;
        }
        var parts = detail.Parts;
        var part = parts.ToList().FindIndex(p => p.Cid == CurrentCid);
        if (part >= 0 && part + delta >= 0 && part + delta < parts.Count)
        {
            return new PlayerLaunchRequest(detail.Bvid, parts[part + delta].Cid, detail.Title, detail.Cover) { KeepPart = true };
        }
        if (Episodes is { IsSeason: true } season && EpisodeIndex >= 0
            && EpisodeIndex + delta >= 0 && EpisodeIndex + delta < season.Entries.Count)
        {
            return season.RequestFor(season.Entries[EpisodeIndex + delta], detail);
        }
        return null;
    }

    /// <summary>Opens an entry of the 选集 lists; the one being played stays as it is.</summary>
    public void OpenEpisode(EpisodeEntry entry)
    {
        if (Episodes is { } list && entry.Index != EpisodeIndex)
        {
            Open(list.RequestFor(entry, Detail));
        }
    }

    /// <summary>
    /// Moves the opened video to the part the account last watched, before playback has started; the video is not
    /// opened anew. False when the video has no such part.
    /// </summary>
    public bool ResumePart(long cid)
    {
        if (Detail is not { } detail || detail.Parts.FirstOrDefault(p => p.Cid == cid) is not { } part)
        {
            return false;
        }
        PartInfo = null;
        Duration = part.DurationSeconds;
        CurrentCid = cid;
        _ = LoadPartInfoAsync(detail.Aid, cid, _loadCts?.Token ?? CancellationToken.None);
        return true;
    }

    public void SetVolume(int value)
    {
        Volume = Math.Clamp(value, 0, 100);
        IsMuted = Volume == 0;
    }

    public void ToggleMute()
    {
        if (IsMuted && Volume == 0)
        {
            Volume = 50;
        }
        IsMuted = !IsMuted;
    }

    public void StepSpeed(bool up)
    {
        var next = up
            ? SpeedSteps.FirstOrDefault(s => s > Speed + 0.001, SpeedSteps[^1])
            : SpeedSteps.LastOrDefault(s => s < Speed - 0.001, SpeedSteps[0]);
        SetSpeed(next);
    }

    public void SetSpeed(double speed) => Speed = speed;

    public void ToggleDanmaku() => IsDanmakuEnabled = !IsDanmakuEnabled;

    /// <summary>State the official client resets when the window is hidden.</summary>
    public void OnWindowHidden()
    {
        IsPlaying = false;
        Speed = 1.0;
    }

    #endregion
}
