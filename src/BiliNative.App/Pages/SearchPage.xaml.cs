using System.Globalization;
using BiliNative.App.Controls;
using BiliNative.App.Models;
using BiliNative.App.Navigation;
using BiliNative.App.Pages.Home;
using BiliNative.App.Player;
using BiliNative.App.Services;
using BiliNative.Network;
using BiliNative.Network.Media;
using BiliNative.Network.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;

namespace BiliNative.App.Pages;

/// <summary>
/// Search result page (/page/search-page): the 视频, 番剧, 影视 and 用户 results of a keyword, each tab with its count,
/// its grid and a pager; the video tab adds the sort order and the duration filter
/// (docs/ui-spec/02-main-window.md section 9.2). The navigation parameter is the keyword.
/// </summary>
/// <remarks>
/// A tab loads when it is first shown. One request runs at a time: switching tabs cancels the running one, and a tab
/// left unfinished loads again when it is shown next.
/// </remarks>
public sealed partial class SearchPage : Page
{
    private const int VideoPageSize = 36;

    // 42 fills whole rows of both poster layouts (6 and 7 columns), 36 of both user layouts (2 and 3 columns).
    private const int SeasonPageSize = 42;
    private const int UserPageSize = 36;
    private const int PagerWindow = 2;
    private const int CountCap = 99;
    private const int PosterWidth = 450;
    private const int PosterHeight = 600;
    private const string ScoreColor = "#FFB112";

    /// <summary>relation/modify answer for following a user the account already follows.</summary>
    private const int AlreadyFollowingCode = 22014;

    private readonly ResultTab[] _tabs;
    private ResultTab _active;
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _relationCts;
    private Task<SearchOverview?> _overview = Task.FromResult<SearchOverview?>(null);
    private SearchVideoOrder _order = SearchVideoOrder.TotalRank;
    private SearchVideoDuration _duration = SearchVideoDuration.All;
    private bool _ready;

    public SearchPage()
    {
        InitializeComponent();

        _tabs =
        [
            new ResultTab(ResultKind.Video, "视频", VideoRepeater, 20),
            new ResultTab(ResultKind.Bangumi, "番剧", BangumiRepeater, 14),
            new ResultTab(ResultKind.Cinema, "影视", CinemaRepeater, 14),
            new ResultTab(ResultKind.User, "用户", UserRepeater, 12),
        ];
        _active = _tabs[0];

        VideoRepeater.ItemTemplate = new VideoCardFactory(
            item => PlayerWindowManager.Open(new PlayerLaunchRequest(item.Bvid, item.Cid, item.Title, item.CoverUrl)),
            (_, _) => { },
            _ => []);
        BangumiRepeater.ItemTemplate = new HomeCardFactory { SkeletonShape = MediaCardShape.Vertical };
        CinemaRepeater.ItemTemplate = new HomeCardFactory { SkeletonShape = MediaCardShape.Vertical };
        UserRepeater.ItemTemplate = new SearchUserCardFactory(OpenUser, item => _ = ToggleFollowAsync(item));
        foreach (var tab in _tabs)
        {
            tab.Repeater.ItemsSource = tab.Feed;
            TypeTabs.Children.Add(BuildTabHeader(tab));
        }

        SizeChanged += (_, _) => UpdateColumns();
        ThemeBrushes.Track(this, () =>
        {
            SkeletonShimmer.UpdateTheme(this);
            UpdateTabHeaders();
        });
        Loaded += (_, _) =>
        {
            AccountService.Changed += OnAccountChanged;
            SkeletonShimmer.UpdateTheme(this);
            UpdateColumns();
            UpdateShimmer();
            ShowActiveTab();
        };
        Unloaded += (_, _) =>
        {
            AccountService.Changed -= OnAccountChanged;
            _loadCts?.Cancel();
            _relationCts?.Cancel();
            SkeletonShimmer.Stop();
        };
    }

    private enum ResultKind
    {
        Video,
        Bangumi,
        Cinema,
        User,
    }

    /// <summary>The searched keyword.</summary>
    public string Keyword { get; private set; } = string.Empty;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        Keyword = (e.Parameter as NavigationArgs)?.Parameter as string ?? string.Empty;
        _ready = true;
        if (Keyword.Trim().Length > 0)
        {
            _overview = LoadOverviewAsync(Keyword);
        }
        _ = LoadAsync(_active, 1);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _loadCts?.Cancel();
        _relationCts?.Cancel();
    }

    private void UpdateColumns()
    {
        if (XamlRoot is null)
        {
            return;
        }
        var width = XamlRoot.Size.Width;
        VideoLayout.Columns = Breakpoints.VideoGrid(width);
        BangumiLayout.Columns = CinemaLayout.Columns = Breakpoints.PosterGrid(width);
        UserLayout.Columns = Breakpoints.SearchCardGrid(width);
    }

    private void UpdateShimmer()
    {
        if (IsLoaded && _tabs.Any(tab => tab.Feed.SkeletonCount > 0))
        {
            SkeletonShimmer.Start();
        }
        else
        {
            SkeletonShimmer.Stop();
        }
    }

    #region Type tabs

    // Tab: label 16px medium (pink when selected or hovered) + count capsule, 18x3 pink bar under the selected label.
    private Button BuildTabHeader(ResultTab tab)
    {
        tab.Label = new TextBlock
        {
            Text = tab.Title,
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.Medium,
            LineHeight = 22,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
        };
        tab.CountText = new TextBlock { FontSize = 12 };
        tab.CountCapsule = new Border
        {
            Padding = new Thickness(6, 1, 6, 1),
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(8),
            Visibility = Visibility.Collapsed,
            Child = tab.CountText,
        };
        tab.Indicator = new Rectangle
        {
            Width = 18,
            Height = 3,
            Margin = new Thickness(0, 6, 0, -10),
            HorizontalAlignment = HorizontalAlignment.Left,
            RadiusX = 1.5,
            RadiusY = 1.5,
        };
        var button = new Button
        {
            Style = (Style)Application.Current.Resources["BiliBareButtonStyle"],
            Padding = new Thickness(0, 10, 24, 10),
            Content = new StackPanel
            {
                Children =
                {
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { tab.Label, tab.CountCapsule } },
                    tab.Indicator,
                },
            },
        };
        button.Click += (_, _) => SelectTab(tab);
        button.PointerEntered += (_, _) =>
        {
            tab.IsHovered = true;
            UpdateTabHeaders();
        };
        button.PointerExited += (_, _) =>
        {
            tab.IsHovered = false;
            UpdateTabHeaders();
        };
        return button;
    }

    private void UpdateTabHeaders()
    {
        var pink = ThemeBrushes.Get(this, "BrandPinkBrush");
        var text = ThemeBrushes.Get(this, "Text1Brush");
        var muted = ThemeBrushes.Get(this, "Text3Brush");
        var capsule = ThemeBrushes.Get(this, "GraphBgRegularBrush");
        foreach (var tab in _tabs)
        {
            var selected = ReferenceEquals(tab, _active);
            tab.Label!.Foreground = selected || tab.IsHovered ? pink : text;
            tab.Indicator!.Fill = pink;
            tab.Indicator.Opacity = selected ? 1 : 0;
            tab.CountCapsule!.Background = capsule;
            tab.CountText!.Foreground = muted;
            tab.CountCapsule.Visibility = tab.Count is null ? Visibility.Collapsed : Visibility.Visible;
            tab.CountText.Text = tab.Count is { } count
                ? count > CountCap ? $"{CountCap}+" : count.ToString(CultureInfo.InvariantCulture)
                : string.Empty;
        }
    }

    private void SelectTab(ResultTab tab)
    {
        if (ReferenceEquals(tab, _active))
        {
            return;
        }
        _active = tab;
        Scroller.ChangeView(null, 0, null, true);
        if (tab.IsLoaded)
        {
            ShowActiveTab();
        }
        else
        {
            _ = LoadAsync(tab, tab.Page);
        }
    }

    /// <summary>Shows the active tab's grid, filters, placeholder and pager.</summary>
    private void ShowActiveTab()
    {
        foreach (var tab in _tabs)
        {
            tab.Repeater.Visibility = ReferenceEquals(tab, _active) ? Visibility.Visible : Visibility.Collapsed;
        }
        var video = _active.Kind == ResultKind.Video;
        OrderRow.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
        DurationFilters.Visibility = video && MoreFiltersRotation.Angle < 0 ? Visibility.Visible : Visibility.Collapsed;

        if (_active.PlaceholderText is { } placeholder)
        {
            Empty.Text = placeholder;
            RetryButton.Visibility = _active.CanRetry ? Visibility.Visible : Visibility.Collapsed;
            Placeholder.Visibility = Visibility.Visible;
        }
        else
        {
            Placeholder.Visibility = Visibility.Collapsed;
        }
        UpdateTabHeaders();
        BuildPager();
    }

    #endregion

    #region Loading

    private async Task LoadAsync(ResultTab tab, int page)
    {
        _loadCts?.Cancel();
        if (Keyword.Trim().Length == 0)
        {
            return;
        }
        var cts = _loadCts = new CancellationTokenSource();
        tab.Page = page;
        tab.IsLoaded = false;
        tab.TotalPages = 0;
        tab.PlaceholderText = null;
        tab.Feed.ResetToSkeletons(tab.SkeletonCount);
        if (ReferenceEquals(tab, _active))
        {
            ShowActiveTab();
            Scroller.ChangeView(null, 0, null, true);
        }
        UpdateShimmer();

        try
        {
            var result = await FetchAsync(tab.Kind, page, cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }
            tab.Feed.ResolveSkeletons(0, tab.Feed.SkeletonCount, result.Items);
            tab.TotalPages = result.TotalPages;
            tab.Count = result.TotalResults;
            tab.IsLoaded = true;
            if (result.Items.Count == 0)
            {
                tab.PlaceholderText = "没有找到相关内容";
                tab.CanRetry = false;
            }
            if (tab.Kind == ResultKind.User)
            {
                _ = LoadRelationsAsync();
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested)
            {
                return;
            }
            AppLog.Write("search", $"loading {tab.Kind} results failed: {ex.Message}");
            tab.Feed.RemoveSkeletons(0, tab.Feed.SkeletonCount);
            tab.PlaceholderText = "加载失败，请稍后重试";
            tab.CanRetry = true;
            BiliToast.Show(this, await ApiErrors.FailureMessageAsync(ex, "加载失败，请重试"));
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                UpdateShimmer();
                ShowActiveTab();
            }
        }
    }

    private async Task<ResultPage> FetchAsync(ResultKind kind, int page, CancellationToken cancellationToken)
    {
        switch (kind)
        {
            case ResultKind.Video:
            {
                var result = await App.Bili.Search.SearchVideosAsync(
                    new SearchVideoQuery(Keyword) { Page = page, PageSize = VideoPageSize, Order = _order, Duration = _duration },
                    cancellationToken);
                return new ResultPage(result.Items.Select(object (item) => ToItem(item)).ToList(), result.TotalResults, result.TotalPages);
            }
            case ResultKind.User:
            {
                var result = await App.Bili.Search.SearchUsersAsync(Keyword, page, UserPageSize, cancellationToken);
                return new ResultPage(result.Items.Select(object (user) => new SearchUserItem(user)).ToList(), result.TotalResults, result.TotalPages);
            }
            default:
            {
                var result = await FetchSeasonsAsync(
                    kind == ResultKind.Bangumi ? SearchSeasonKind.Bangumi : SearchSeasonKind.Cinema, page, cancellationToken);
                return new ResultPage(result.Items.Select(object (season) => ToItem(season)).ToList(), result.TotalResults, result.TotalPages);
            }
        }
    }

    /// <summary>
    /// Risk control throttles the typed search, anonymous sessions above all, while the keyword's overview keeps
    /// answering; a refused first page then shows the seasons the overview lists.
    /// </summary>
    private async Task<SearchSeasonPage> FetchSeasonsAsync(SearchSeasonKind kind, int page, CancellationToken cancellationToken)
    {
        try
        {
            return await App.Bili.Search.SearchSeasonsAsync(Keyword, kind, page, SeasonPageSize, cancellationToken);
        }
        catch (BiliApiException ex) when (ex.IsRiskControl && page == 1)
        {
            if (await _overview is not { } overview)
            {
                throw;
            }
            cancellationToken.ThrowIfCancellationRequested();
            var seasons = kind == SearchSeasonKind.Bangumi ? overview.Bangumi : overview.Cinema;
            var count = kind == SearchSeasonKind.Bangumi ? overview.BangumiCount : overview.CinemaCount;
            if (seasons.Count == 0 && count > 0)
            {
                throw;
            }
            return new SearchSeasonPage(seasons, 1, seasons.Count, 1);
        }
    }

    /// <summary>Loads the keyword's overview and shows its counts on the tabs that have not loaded yet; null when it fails.</summary>
    private async Task<SearchOverview?> LoadOverviewAsync(string keyword)
    {
        try
        {
            var overview = await App.Bili.Search.GetOverviewAsync(keyword);
            if (IsLoaded && keyword == Keyword)
            {
                foreach (var tab in _tabs)
                {
                    tab.Count ??= tab.Kind switch
                    {
                        ResultKind.Video => overview.VideoCount,
                        ResultKind.Bangumi => overview.BangumiCount,
                        ResultKind.Cinema => overview.CinemaCount,
                        _ => overview.UserCount,
                    };
                }
                UpdateTabHeaders();
            }
            return overview;
        }
        catch (Exception ex) when (ex is BiliApiException or HttpRequestException or TaskCanceledException)
        {
            AppLog.Write("search", $"loading the overview failed: {ex.Message}");
            return null;
        }
    }

    private static VideoCardItem ToItem(SearchVideoResult result)
    {
        var card = result.Card;
        return new VideoCardItem(
            card.Bvid,
            card.Aid,
            card.Cid,
            card.Title,
            card.CoverUrl,
            card.Owner.Mid,
            card.Owner.Name,
            card.Owner.FaceUrl,
            card.Stat.View,
            card.Stat.Danmaku,
            card.DurationSeconds,
            card.PublishedAt,
            TitleSegments: result.TitleSegments);
    }

    // Poster card: score at the bottom right of the cover, kind / region / year / episode note under the title.
    private static MediaCardItem ToItem(SearchSeasonResult season)
    {
        var notes = new List<string>(4);
        void Add(string? note)
        {
            if (!string.IsNullOrWhiteSpace(note))
            {
                notes.Add(note.Trim());
            }
        }
        Add(season.TypeName);
        Add(season.Areas);
        Add(season.PublishedAt > DateTimeOffset.MinValue
            ? season.PublishedAt.ToOffset(TimeSpan.FromHours(8)).Year.ToString(CultureInfo.InvariantCulture)
            : null);
        Add(season.EpisodeNote);

        return new MediaCardItem(
            MediaCardShape.Vertical,
            season.Title,
            BiliImageUrl.Resize(season.CoverUrl, PosterWidth, PosterHeight, BiliImageFormat.Jpeg),
            string.Join(" · ", notes),
            Uri.TryCreate(season.Url, UriKind.Absolute, out var link) ? link : new Uri($"https://www.bilibili.com/bangumi/play/ss{season.SeasonId}"),
            StatsRight: season.Score?.ToString("0.0", CultureInfo.InvariantCulture),
            StatsRightColor: ScoreColor,
            BadgeText: season.BadgeText,
            BadgeColor: season.BadgeColor,
            TitleSegments: season.TitleSegments);
    }

    private sealed record ResultPage(IReadOnlyList<object> Items, int TotalResults, int TotalPages);

    /// <summary>State of one result tab: its grid, paging and the header elements that show its count.</summary>
    private sealed class ResultTab(ResultKind kind, string title, ItemsRepeater repeater, int skeletonCount)
    {
        public ResultKind Kind { get; } = kind;

        public string Title { get; } = title;

        public ItemsRepeater Repeater { get; } = repeater;

        public int SkeletonCount { get; } = skeletonCount;

        public RecommendFeedCollection Feed { get; } = new();

        public int Page { get; set; } = 1;

        public int TotalPages { get; set; }

        /// <summary>Result count shown in the capsule; null until it is known.</summary>
        public int? Count { get; set; }

        /// <summary>True once the current page is shown (or found empty); a cancelled or failed load leaves it false.</summary>
        public bool IsLoaded { get; set; }

        public string? PlaceholderText { get; set; }

        public bool CanRetry { get; set; }

        public bool IsHovered { get; set; }

        public TextBlock? Label { get; set; }

        public Border? CountCapsule { get; set; }

        public TextBlock? CountText { get; set; }

        public Rectangle? Indicator { get; set; }
    }

    #endregion

    #region Users

    private static void OpenUser(SearchUserItem item) => SpaceNavigation.Open(item.Mid);

    private ResultTab UserTab => _tabs[(int)ResultKind.User];

    private IEnumerable<SearchUserItem> Users => UserTab.Feed.OfType<SearchUserItem>();

    /// <summary>Marks the listed users the account follows; anonymous sessions follow nobody.</summary>
    private async Task LoadRelationsAsync()
    {
        _relationCts?.Cancel();
        var users = Users.ToList();
        if (!AccountService.IsLoggedIn)
        {
            foreach (var user in users)
            {
                user.SetFollowing(false);
            }
            return;
        }
        if (users.Count == 0)
        {
            return;
        }

        var cts = _relationCts = new CancellationTokenSource();
        try
        {
            var followed = await App.Bili.Interaction.GetFollowedAsync(users.Select(user => user.Mid), cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }
            foreach (var user in users)
            {
                if (!user.IsBusy)
                {
                    user.SetFollowing(followed.Contains(user.Mid));
                }
            }
        }
        catch (Exception ex) when (ex is BiliApiException or HttpRequestException or OperationCanceledException)
        {
            if (!cts.IsCancellationRequested)
            {
                // The buttons stay at 关注; following a user who is already followed is reported as followed.
                AppLog.Write("search", $"loading follow states failed: {ex.Message}");
            }
        }
    }

    private void OnAccountChanged()
    {
        if (!UserTab.IsLoaded)
        {
            return;
        }
        foreach (var user in Users)
        {
            user.Refresh();
        }
        _ = LoadRelationsAsync();
    }

    /// <summary>
    /// Follows or unfollows a user after a login. The button changes at once and returns to its previous state when
    /// the request fails.
    /// </summary>
    private async Task ToggleFollowAsync(SearchUserItem item)
    {
        if (item.IsBusy)
        {
            return;
        }
        item.IsBusy = true;
        try
        {
            if (!await AccountService.RequireLoginAsync(this))
            {
                return;
            }
            var follow = !item.IsFollowing;
            item.ApplyFollow(follow);
            try
            {
                await App.Bili.Interaction.SetFollowingAsync(item.Mid, follow, FollowSource.Search);
                BiliToast.Show(this, follow ? "关注成功" : "已取消关注");
            }
            catch (BiliApiException ex) when (follow && ex.Code == AlreadyFollowingCode)
            {
                // Already followed (the state was not known, e.g. right after the login): only the count is undone.
                item.ApplyFollow(false);
                item.SetFollowing(true);
            }
            catch (Exception ex) when (ex is BiliApiException or HttpRequestException or TaskCanceledException)
            {
                AppLog.Write("search", $"{(follow ? "follow" : "unfollow")} failed: {ex.Message}");
                item.ApplyFollow(!follow);
                BiliToast.Show(this, await ApiErrors.FailureMessageAsync(ex, follow ? "关注失败，请重试" : "取消关注失败，请重试"));
            }
        }
        finally
        {
            item.IsBusy = false;
        }
    }

    #endregion

    #region Pager

    // 上一页 / 下一页 74 wide, page numbers 34x34, current page pink; first and last page always shown, gaps as "...".
    private void BuildPager()
    {
        Pager.Children.Clear();
        var current = _active.Page;
        var total = _active.TotalPages;
        if (!_active.IsLoaded || total <= 1)
        {
            Pager.Visibility = Visibility.Collapsed;
            return;
        }

        Pager.Children.Add(PagerButton("上一页", current - 1, 74, current > 1));
        var first = Math.Max(1, current - PagerWindow);
        var last = Math.Min(total, current + PagerWindow);
        if (first > 1)
        {
            Pager.Children.Add(PagerButton("1", 1, 34, true));
            if (first > 2)
            {
                Pager.Children.Add(Ellipsis());
            }
        }
        for (var page = first; page <= last; page++)
        {
            Pager.Children.Add(PagerButton(page.ToString(CultureInfo.InvariantCulture), page, 34, true, page == current));
        }
        if (last < total)
        {
            if (last < total - 1)
            {
                Pager.Children.Add(Ellipsis());
            }
            Pager.Children.Add(PagerButton(total.ToString(CultureInfo.InvariantCulture), total, 34, true));
        }
        Pager.Children.Add(PagerButton("下一页", current + 1, 74, current < total));
        Pager.Visibility = Visibility.Visible;
    }

    private Button PagerButton(string text, int page, double width, bool enabled, bool current = false)
    {
        var button = new Button
        {
            Content = text,
            Width = width,
            Height = 34,
            Padding = new Thickness(0),
            IsEnabled = enabled,
            Style = (Style)Resources[current ? "BiliPinkButtonStyle" : "BiliButtonStyle"],
        };
        if (!current)
        {
            var tab = _active;
            button.Click += (_, _) => _ = LoadAsync(tab, page);
        }
        return button;
    }

    private static TextBlock Ellipsis() => new()
    {
        Text = "...",
        Width = 34,
        VerticalAlignment = VerticalAlignment.Center,
        TextAlignment = TextAlignment.Center,
        FontSize = 14,
    };

    #endregion

    #region Filters

    private void OnOrderChecked(object sender, RoutedEventArgs e)
    {
        // The initially checked button raises this while the page loads, before its Tag is assigned.
        if (!_ready || ((FrameworkElement)sender).Tag is not string tag)
        {
            return;
        }
        _order = Enum.Parse<SearchVideoOrder>(tag);
        _ = LoadAsync(_tabs[(int)ResultKind.Video], 1);
    }

    private void OnDurationChecked(object sender, RoutedEventArgs e)
    {
        // The initially checked button raises this while the page loads, before its Tag is assigned.
        if (!_ready || ((FrameworkElement)sender).Tag is not string tag)
        {
            return;
        }
        _duration = Enum.Parse<SearchVideoDuration>(tag);
        _ = LoadAsync(_tabs[(int)ResultKind.Video], 1);
    }

    private void OnMoreFiltersClick(object sender, RoutedEventArgs e)
    {
        var show = DurationFilters.Visibility != Visibility.Visible;
        DurationFilters.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        MoreFiltersRotation.Angle = show ? -90 : 90;
    }

    private void OnRetryClick(object sender, RoutedEventArgs e) => _ = LoadAsync(_active, _active.Page);

    #endregion
}
