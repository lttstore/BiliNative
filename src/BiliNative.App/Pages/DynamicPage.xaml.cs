using System.Globalization;
using System.Numerics;
using BiliNative.App.Controls;
using BiliNative.App.Controls.Dynamic;
using BiliNative.App.Models;
using BiliNative.App.Navigation;
using BiliNative.App.Pages.Home;
using BiliNative.App.Services;
using BiliNative.Network.Media;
using BiliNative.Network.Models;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace BiliNative.App.Pages;

/// <summary>
/// 动态 (docs/ui-spec/02-main-window.md section 10): 综合 / 视频 tabs in the header slot, the followed uploaders on the
/// left (全部动态 first, a red dot for unseen dynamics, one uploader filters both tabs), the card feed with the
/// 关注直播 column, and the video grid. Logged out, the page asks for a login instead.
/// </summary>
public sealed partial class DynamicPage : Page, IShellPage
{
    private const int AllTab = 0;
    private const int VideoTab = 1;
    private const string VideoTabSetting = "video";
    private const int VideoPageSize = 20;

    private const double FeedColumns = 20 + 595;
    private const double LiveWidth = 260;
    private const double SmallLiveWidth = 116;
    private const double LiveListBottomGap = 76;
    private const int UpSkeletonCount = 10;
    private const int AvatarDecodeSize = 64;
    private const int LiveAvatarDecodeSize = 84;
    private const int CoverWidth = 672;
    private const int CoverHeight = 378;

    /// <summary>The web client's list of followed rooms that are live.</summary>
    private const string LiveFollowingUrl = "https://link.bilibili.com/p/center/index#/user-center/follow/1";

    private readonly HeaderTabStrip _tabs = new();
    private readonly RotateTransform _spin = new();
    private readonly Storyboard _spinBoard = new();
    private readonly bool[] _stale = [true, true];
    private readonly List<UpRow> _upRows = [];

    // Uploaders opened since the uploader list was loaded; their red dots stay hidden when the list is drawn again.
    private readonly HashSet<long> _seenUps = [];
    private CancellationTokenSource? _portalCts;
    private DynamicPortal? _portal;
    private long? _accountMid;
    private long _hostMid;
    private int _tab;
    private bool _atTop = true;
    private bool _smallLive;

    /// <summary>Keeps 关注直播 10 below the top of the scroll area while the cards scroll.</summary>
    private readonly ScrollPin _livePin;

    public DynamicPage()
    {
        InitializeComponent();
        _livePin = new ScrollPin(AllScroller, LiveColumn, LiveShift, () => 0);

        _tab = AppSettings.Current.DynamicTab == VideoTabSetting ? VideoTab : AllTab;
        _tabs.SetItems(["综合", "视频"]);
        _tabs.SelectedIndex = _tab;
        _tabs.SelectionChanged += (_, index) => SelectTab(index);
        ShowTab();

        VideoGrid.ColumnRule = Breakpoints.DynamicVideoGrid;
        VideoGrid.SkeletonCount = VideoPageSize;

        RefreshIcon.RenderTransform = _spin;
        var spin = new DoubleAnimation
        {
            From = 0,
            To = 720,
            Duration = TimeSpan.FromSeconds(0.5),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
        };
        Storyboard.SetTarget(spin, _spin);
        Storyboard.SetTargetProperty(spin, "Angle");
        _spinBoard.Children.Add(spin);
        ToolTipService.SetToolTip(RefreshButton, CreateTooltip("刷新 (F5)"));
        AttachShadow(RefreshShadow);
        AttachShadow(TopShadow);

        Loaded += (_, _) =>
        {
            AccountService.Changed += ApplyAccount;
            ApplyAccount();
        };
        Unloaded += (_, _) => AccountService.Changed -= ApplyAccount;
        ThemeBrushes.Track(this, () => RenderSideLists());
    }

    public FrameworkElement? HeaderContent => _tabs;

    public IEnumerable<FrameworkElement> HeaderInteractiveElements => [_tabs.HitTestArea];

    #region Account

    /// <summary>Shows the feeds of the logged-in account, starting over when the account changed, or the login prompt.</summary>
    private void ApplyAccount()
    {
        var loggedIn = AccountService.IsLoggedIn;
        FeedsRoot.Visibility = loggedIn ? Visibility.Visible : Visibility.Collapsed;
        LoginPlaceholder.Visibility = loggedIn ? Visibility.Collapsed : Visibility.Visible;
        if (!loggedIn)
        {
            _accountMid = null;
            _portalCts?.Cancel();
            _portal = null;
            _seenUps.Clear();
            _upRows.Clear();
            UpList.Children.Clear();
            LiveList.Children.Clear();
            LiveColumn.Visibility = Visibility.Collapsed;
            AllFeed.Clear();
            _stale[AllTab] = _stale[VideoTab] = true;
            return;
        }
        var mid = AccountService.Profile?.Mid ?? 0;
        if (mid == _accountMid)
        {
            return;
        }
        _accountMid = mid;
        _hostMid = 0;
        Refresh(animate: false);
    }

    private async void OnLoginClick(object sender, RoutedEventArgs e)
        // A successful login raises AccountService.Changed, which loads the feeds.
        => await AccountService.RequireLoginAsync(this);

    #endregion

    #region Tabs and loading

    private void SelectTab(int index)
    {
        if (index == _tab)
        {
            return;
        }
        _tab = index;
        AppSettings.Current.DynamicTab = index == VideoTab ? VideoTabSetting : null;
        AppSettings.Current.Save();
        ShowTab();
        EnsureLoaded();
    }

    private void ShowTab()
    {
        // The lists load further pages only while they are visible themselves, so they are hidden with their scrollers.
        AllScroller.Visibility = AllFeed.Visibility = _tab == AllTab ? Visibility.Visible : Visibility.Collapsed;
        VideoScroller.Visibility = VideoGrid.Visibility = _tab == VideoTab ? Visibility.Visible : Visibility.Collapsed;
        UpdateFloatButtons();
    }

    private ScrollViewer ActiveScroller => _tab == VideoTab ? VideoScroller : AllScroller;

    /// <summary>Loads the shown tab when its list is out of date; the other tab loads when it is shown.</summary>
    private void EnsureLoaded()
    {
        if (!AccountService.IsLoggedIn || !_stale[_tab])
        {
            return;
        }
        _stale[_tab] = false;
        ActiveScroller.ChangeView(null, 0, null, true);
        var hostMid = _hostMid;
        if (_tab == AllTab)
        {
            AllFeed.Load((offset, cancellationToken) => App.Bili.Dynamic.GetFeedAsync(DynamicFeedType.All, offset, hostMid, cancellationToken));
        }
        else
        {
            VideoGrid.Load(() => CreateVideoPager(hostMid), null);
        }
    }

    /// <summary>Reloads the uploader list, the live column and the shown tab; the other tab reloads when shown.</summary>
    private void Refresh(bool animate)
    {
        if (!AccountService.IsLoggedIn)
        {
            return;
        }
        if (animate)
        {
            _spinBoard.Begin();
        }
        _stale[AllTab] = _stale[VideoTab] = true;
        _ = LoadPortalAsync();
        EnsureLoaded();
    }

    private static HomeGridPager CreateVideoPager(long hostMid)
    {
        string? offset = null;
        return async cancellationToken =>
        {
            var page = await App.Bili.Dynamic.GetFeedAsync(DynamicFeedType.Video, offset, hostMid, cancellationToken);
            offset = page.Offset;
            var items = page.Items.Select(ToVideo).OfType<object>().ToList();
            return new HomeGridPage(items, !page.HasMore || page.Offset is null || page.Items.Count == 0);
        };
    }

    private static HotVideoItem? ToVideo(DynamicItem item)
    {
        if (item.Content is not DynamicVideoContent video)
        {
            return null;
        }
        return new HotVideoItem(new VideoCardItem(
            video.Bvid,
            video.Aid,
            0,
            video.Title,
            BiliImageUrl.Resize(video.CoverUrl, CoverWidth, CoverHeight, BiliImageFormat.Jpeg),
            item.Author.Mid,
            item.Author.Name,
            item.Author.FaceUrl,
            ParseCount(video.PlayText),
            ParseCount(video.DanmakuText),
            ParseDuration(video.DurationText),
            item.Author.PublishedAt));
    }

    /// <summary>Reads counts the server formats as "1234", "1.2万" or "3亿"; anything else is 0.</summary>
    private static long ParseCount(string text)
    {
        var unit = text.EndsWith('万') ? 10_000d : text.EndsWith('亿') ? 100_000_000d : 1d;
        var number = unit > 1 ? text[..^1] : text;
        return double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? (long)(value * unit) : 0;
    }

    /// <summary>Reads "mm:ss" or "h:mm:ss"; anything else is 0.</summary>
    private static int ParseDuration(string text)
    {
        var seconds = 0;
        foreach (var part in text.Split(':'))
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
            {
                return 0;
            }
            seconds = seconds * 60 + value;
        }
        return seconds;
    }

    #endregion

    #region Uploaders and live rooms

    private async Task LoadPortalAsync()
    {
        _portalCts?.Cancel();
        var cts = _portalCts = new CancellationTokenSource();
        if (_portal is null)
        {
            ShowUpSkeletons();
        }
        try
        {
            var portal = await App.Bili.Dynamic.GetPortalAsync(cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }
            _portal = portal;
            _seenUps.Clear();
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested)
            {
                return;
            }
            AppLog.Write("dynamic", $"loading the uploader list failed: {ex.Message}");
            _portal ??= new DynamicPortal([], [], 0);
        }

        // A filtered uploader who is no longer followed falls back to 全部动态.
        if (_hostMid != 0 && _portal.Ups.All(up => up.Mid != _hostMid))
        {
            _hostMid = 0;
            _stale[AllTab] = _stale[VideoTab] = true;
            EnsureLoaded();
        }
        RenderSideLists();
    }

    private void RenderSideLists()
    {
        if (_portal is null)
        {
            return;
        }
        RenderUpList(_portal.Ups);
        RenderLiveColumn(_portal);
    }

    private void ShowUpSkeletons()
    {
        UpList.Children.Clear();
        _upRows.Clear();
        for (var i = 0; i < UpSkeletonCount; i++)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Height = 52,
                Padding = new Thickness(20, 0, 20, 0),
                Spacing = 10,
            };
            row.Children.Add(new Ellipse { Width = 32, Height = 32, Fill = SkeletonShimmer.Brush, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new Border
            {
                Width = 147,
                Height = 20,
                CornerRadius = new CornerRadius(4),
                Background = SkeletonShimmer.Brush,
                VerticalAlignment = VerticalAlignment.Center,
            });
            UpList.Children.Add(row);
        }
        // The feed loading at the same time runs the shared shimmer animation.
        SkeletonShimmer.UpdateTheme(this);
    }

    private void RenderUpList(IReadOnlyList<DynamicUpdatedUp> ups)
    {
        UpList.Children.Clear();
        _upRows.Clear();
        AddUpRow(0, "全部动态", null, false);
        foreach (var up in ups)
        {
            AddUpRow(up.Mid, up.Name, up.FaceUrl, up.HasUpdate && !_seenUps.Contains(up.Mid));
        }
        UpdateUpRows();
    }

    /// <summary>One 228x52 row: a red dot at the left edge for unseen dynamics, the avatar 32 and the name 14px / 17.5.</summary>
    private void AddUpRow(long mid, string name, string? faceUrl, bool hasUpdate)
    {
        var row = new Grid { Height = 52, CornerRadius = new CornerRadius(8), Padding = new Thickness(20, 0, 20, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());

        var dot = new Ellipse
        {
            Width = 6,
            Height = 6,
            Margin = new Thickness(-14, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Fill = ThemeBrushes.Get(this, "StressRedBrush"),
            Visibility = hasUpdate ? Visibility.Visible : Visibility.Collapsed,
        };
        FrameworkElement avatar;
        if (faceUrl is null)
        {
            avatar = new Grid
            {
                Width = 32,
                Height = 32,
                CornerRadius = new CornerRadius(16),
                Background = ThemeBrushes.Get(this, "BrandPinkThinBrush"),
                Children =
                {
                    new BiliIcon
                    {
                        Glyph = "SidebarDynamic",
                        Width = 20,
                        Height = 20,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Foreground = ThemeBrushes.Get(this, "BrandPinkBrush"),
                    },
                },
            };
        }
        else
        {
            avatar = Avatar(faceUrl, 32, AvatarDecodeSize);
        }
        avatar.VerticalAlignment = VerticalAlignment.Center;
        var label = new TextBlock
        {
            Text = name,
            FontSize = 14,
            LineHeight = 17.5,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
        };
        Grid.SetColumn(label, 1);
        row.Children.Add(avatar);
        row.Children.Add(label);
        row.Children.Add(dot);

        var entry = new UpRow(mid, row, label, dot);
        HandCursor.Apply(row);
        row.PointerEntered += (_, _) => { entry.IsHovered = true; UpdateUpRows(); };
        row.PointerExited += (_, _) => { entry.IsHovered = false; UpdateUpRows(); };
        row.PointerCanceled += (_, _) => { entry.IsHovered = false; UpdateUpRows(); };
        row.Tapped += (_, _) => SelectUp(entry);
        _upRows.Add(entry);
        UpList.Children.Add(row);
    }

    private void UpdateUpRows()
    {
        foreach (var row in _upRows)
        {
            var selected = row.Mid == _hostMid;
            row.Root.Background = selected
                ? ThemeBrushes.Get(this, "GraphBgRegularBrush")
                : row.IsHovered ? ThemeBrushes.Get(this, "GraphBgThickBrush") : new SolidColorBrush(Colors.Transparent);
            row.Label.Foreground = ThemeBrushes.Get(this, "Text1Brush");
        }
    }

    private void SelectUp(UpRow row)
    {
        // Opening an uploader's dynamics marks them as seen.
        row.Dot.Visibility = Visibility.Collapsed;
        _seenUps.Add(row.Mid);
        if (row.Mid == _hostMid)
        {
            return;
        }
        _hostMid = row.Mid;
        UpdateUpRows();
        _stale[AllTab] = _stale[VideoTab] = true;
        EnsureLoaded();
    }

    private void RenderLiveColumn(DynamicPortal portal)
    {
        LiveList.Children.Clear();
        ApplyLiveLayout();
        if (portal.LiveUsers.Count == 0)
        {
            return;
        }
        LiveTitle.Text = _smallLive ? "关注直播" : $"关注直播 · {portal.LiveCount}";
        LiveTitle.Foreground = ThemeBrushes.Get(this, "Text1Brush");
        LiveMoreButton.Visibility = _smallLive ? Visibility.Collapsed : Visibility.Visible;
        foreach (var user in portal.LiveUsers)
        {
            LiveList.Children.Add(LiveRow(user));
        }
    }

    /// <summary>
    /// A followed room that is live: padding 10, radius 6, avatar 42 in a pink ring with the name 14px and the room
    /// title 12px text3 beside it; the compact column shows the avatar over the name. Rooms open on the website.
    /// </summary>
    private FrameworkElement LiveRow(DynamicLiveUser user)
    {
        var ring = new Grid { Width = 46, Height = 46 };
        ring.Children.Add(new Ellipse { Stroke = ThemeBrushes.Get(this, "BrandPinkBrush"), StrokeThickness = 1.5 });
        var avatar = Avatar(user.FaceUrl, 38, LiveAvatarDecodeSize);
        avatar.HorizontalAlignment = HorizontalAlignment.Center;
        avatar.VerticalAlignment = VerticalAlignment.Center;
        ring.Children.Add(avatar);

        var name = new TextBlock
        {
            Text = user.Name,
            FontSize = _smallLive ? 12 : 14,
            LineHeight = _smallLive ? 16 : 20,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = ThemeBrushes.Get(this, "Text1Brush"),
        };

        Panel content;
        if (_smallLive)
        {
            ring.HorizontalAlignment = HorizontalAlignment.Center;
            name.HorizontalAlignment = HorizontalAlignment.Center;
            content = new StackPanel { Spacing = 6, Children = { ring, name } };
        }
        else
        {
            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 4 };
            info.Children.Add(name);
            info.Children.Add(new TextBlock
            {
                Text = user.Title,
                FontSize = 12,
                LineHeight = 16,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = ThemeBrushes.Get(this, "Text3Brush"),
            });
            Grid.SetColumn(info, 1);
            grid.Children.Add(ring);
            grid.Children.Add(info);
            content = grid;
        }

        var row = new Border
        {
            Padding = new Thickness(10),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Colors.Transparent),
            Child = content,
        };
        HandCursor.Apply(row);
        row.PointerEntered += (_, _) => row.Background = ThemeBrushes.Get(this, "GraphBgThickBrush");
        row.PointerExited += (_, _) => row.Background = new SolidColorBrush(Colors.Transparent);
        row.PointerCanceled += (_, _) => row.Background = new SolidColorBrush(Colors.Transparent);
        row.Tapped += (_, _) => DynamicActions.OpenWeb(user.Url);
        return row;
    }

    private void OnLiveMoreClick(object sender, RoutedEventArgs e) => DynamicActions.OpenWeb(LiveFollowingUrl);

    private void OnMainAreaSizeChanged(object sender, SizeChangedEventArgs e) => UpdateLiveLayout();

    /// <summary>
    /// The column takes 260 next to the cards when there is room, the compact 116 when there is less, and is hidden
    /// when not even that fits; its list ends 151 above the window bottom.
    /// </summary>
    private void UpdateLiveLayout()
    {
        var small = _smallLive;
        ApplyLiveLayout();
        if (small != _smallLive && _portal is { } portal)
        {
            RenderLiveColumn(portal);
        }
    }

    private void ApplyLiveLayout()
    {
        var available = MainArea.ActualWidth;
        var hasRooms = _portal is { LiveUsers.Count: > 0 };
        _smallLive = available < FeedColumns + LiveWidth;
        var fits = available >= FeedColumns + SmallLiveWidth;
        LiveColumn.Visibility = hasRooms && fits ? Visibility.Visible : Visibility.Collapsed;
        LiveColumn.Width = _smallLive ? SmallLiveWidth : LiveWidth;
        LiveScroller.MaxHeight = Math.Max(0, AllScroller.ViewportHeight - LiveListBottomGap);
    }

    private static Ellipse Avatar(string url, double size, int decodeSize)
    {
        var face = url.Length > 0 ? BiliImageUrl.Resize(url, decodeSize, decodeSize) : "ms-appx:///Assets/Images/avatar-default.png";
        return new Ellipse
        {
            Width = size,
            Height = size,
            Fill = Uri.TryCreate(face, UriKind.Absolute, out var uri)
                ? new ImageBrush
                {
                    ImageSource = new BitmapImage(uri) { DecodePixelWidth = decodeSize, DecodePixelType = DecodePixelType.Logical },
                    Stretch = Stretch.UniformToFill,
                }
                : null,
        };
    }

    private sealed class UpRow(long mid, Grid root, TextBlock label, Ellipse dot)
    {
        public long Mid { get; } = mid;

        public Grid Root { get; } = root;

        public TextBlock Label { get; } = label;

        public Ellipse Dot { get; } = dot;

        public bool IsHovered { get; set; }
    }

    #endregion

    #region Floating buttons

    private void OnScrollViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        UpdateFloatButtons();
    }

    private void UpdateFloatButtons()
    {
        var atTop = ActiveScroller.VerticalOffset < 1;
        if (atTop == _atTop)
        {
            return;
        }
        _atTop = atTop;
        TopHost.Visibility = atTop ? Visibility.Collapsed : Visibility.Visible;
        FloatPanel.Margin = new Thickness(0, 0, 20, atTop ? 80 : 30);
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => Refresh(animate: true);

    private void OnRefreshAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        Refresh(animate: true);
    }

    private void OnBackToTopClick(object sender, RoutedEventArgs e) => ActiveScroller.ChangeView(null, 0, null, false);

    private static ToolTip CreateTooltip(string text) => new()
    {
        Content = text,
        Placement = PlacementMode.Left,
        Background = new SolidColorBrush(Color.FromArgb(0xCC, 0, 0, 0)),
        Foreground = new SolidColorBrush(Colors.White),
        BorderThickness = new Thickness(0),
        Padding = new Thickness(10, 5, 10, 5),
        CornerRadius = new CornerRadius(4),
        FontSize = 12,
    };

    // Floating buttons cast `0 0 30px rgba(0,0,0,.1)`; the shadow sprite sits behind the button.
    private static void AttachShadow(FrameworkElement host)
    {
        var compositor = ElementCompositionPreview.GetElementVisual(host).Compositor;
        var shadow = compositor.CreateDropShadow();
        shadow.BlurRadius = 30;
        shadow.Opacity = 0.1f;
        shadow.Color = Colors.Black;
        shadow.Offset = Vector3.Zero;
        var sprite = compositor.CreateSpriteVisual();
        sprite.Shadow = shadow;
        ElementCompositionPreview.SetElementChildVisual(host, sprite);
        host.SizeChanged += (_, e) => sprite.Size = new Vector2((float)e.NewSize.Width, (float)e.NewSize.Height);
    }

    #endregion
}
