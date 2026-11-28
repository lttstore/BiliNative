using System.Globalization;
using BiliNative.App.Controls;
using BiliNative.App.Models;
using BiliNative.App.Pages.Home;
using BiliNative.App.Player;
using BiliNative.App.Services;
using BiliNative.Network;
using BiliNative.Network.Models;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BiliNative.App.Pages.Space;

/// <summary>
/// 投稿 tab of the space page: the user's videos in a grid, sorted newest first, by views or by favorites, loaded a
/// page at a time while scrolling. Shows skeletons while a page loads, and an empty, private or failure placeholder.
/// </summary>
internal sealed partial class SpaceVideoTab : UserControl
{
    private const int PageSize = 40;
    private const double LoadMoreThreshold = 400;
    private const double RetryScrollDistance = 50;

    private static readonly SpaceVideoOrder[] Orders = [SpaceVideoOrder.PubDate, SpaceVideoOrder.Click, SpaceVideoOrder.Favorite];

    private readonly SpaceTabContext _context;
    private readonly RecommendFeedCollection _feed = new();
    private CancellationTokenSource? _loadCts;
    private SpaceVideoOrder _order = SpaceVideoOrder.PubDate;
    private int _nextPage = 1;
    private double _failedOffset;
    private bool _started;
    private bool _loading;
    private bool _failed;
    private bool _exhausted;

    public SpaceVideoTab(SpaceTabContext context)
    {
        _context = context;
        InitializeComponent();

        OrderBar.SetItems(["最新发布", "最多播放", "最多收藏"]);
        OrderBar.SelectedIndex = 0;
        OrderBar.SelectionChanged += (_, index) =>
        {
            _order = Orders[index];
            Reload();
        };

        Repeater.ItemsSource = _feed;
        Repeater.ItemTemplate = new VideoCardFactory(
            item => PlayerWindowManager.Open(new PlayerLaunchRequest(item.Bvid, item.Cid, item.Title, item.CoverUrl)),
            (_, _) => { },
            _ => []);

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += (_, _) => UpdateColumns();
        ActualThemeChanged += (_, _) => SkeletonShimmer.UpdateTheme(this);
    }

    #region Lifetime

    // The tab is taken out of the page while another tab is shown; its cards stay and loading carries on when it returns.
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _context.Scroller.ViewChanged += OnScrollViewChanged;
        SkeletonShimmer.UpdateTheme(this);
        UpdateColumns();
        if (!_started)
        {
            _started = true;
            Reload();
        }
        else
        {
            UpdateShimmer();
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, CheckLoadMore);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _context.Scroller.ViewChanged -= OnScrollViewChanged;
        SkeletonShimmer.Stop();
    }

    private void UpdateColumns()
    {
        if (XamlRoot is not null)
        {
            GridLayout.Columns = Breakpoints.VideoGrid(XamlRoot.Size.Width);
        }
    }

    #endregion

    #region Loading

    private void Reload() => _ = ReloadAsync();

    private async Task ReloadAsync()
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        _failed = false;
        _exhausted = false;
        _nextPage = 1;
        CountText.Text = string.Empty;
        _feed.ResetToSkeletons(PageSize);
        UpdateShimmer();
        ShowPlaceholder(null);
        _context.ScrollToContentTop();
        await LoadPageAsync(0, cts);
    }

    private async Task LoadMoreAsync()
    {
        var cts = _loadCts ??= new CancellationTokenSource();
        var start = _feed.Count;
        _feed.AppendSkeletons(PageSize);
        UpdateShimmer();
        await LoadPageAsync(start, cts);
    }

    // The pending skeletons are the tail of the grid.
    private int PendingStart(int start) => Math.Clamp(_feed.Count - PageSize, 0, start);

    private async Task LoadPageAsync(int start, CancellationTokenSource cts)
    {
        _loading = true;
        var page = _nextPage;
        try
        {
            var result = await App.Bili.Space.GetVideosAsync(_context.Mid, _order, page, PageSize, cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }
            var known = _feed.OfType<VideoCardItem>().Select(card => card.Aid).ToHashSet();
            var items = result.Items.Select(ToItem).Where(item => known.Add(item.Aid)).ToList();
            _nextPage = page + 1;
            _exhausted = result.IsLast;
            _feed.ResolveSkeletons(PendingStart(start), PageSize, items);
            CountText.Text = result.TotalCount > 0
                ? $"共 {result.TotalCount.ToString(CultureInfo.InvariantCulture)} 个视频"
                : string.Empty;
            ShowPlaceholder(_feed.Count == 0 ? EmptyText() : null);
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
            AppLog.Write("space", $"loading videos page {page} ({_order}) failed: {ex.Message}");
            _feed.RemoveSkeletons(PendingStart(start), PageSize);
            if (ex is BiliApiException { Code: SpaceErrors.PrivacyCode })
            {
                // Nothing to retry: the user keeps the uploads private.
                _exhausted = true;
                ShowPlaceholder("该用户设置了隐私，投稿不可见", canRetry: false);
                return;
            }
            _failed = true;
            _failedOffset = _context.Scroller.VerticalOffset;
            if (_feed.Count == 0)
            {
                ShowPlaceholder(SpaceErrors.IsThrottled(ex) ? "请求过于频繁，请稍后重试" : "加载失败，请稍后重试", canRetry: true);
            }
            BiliToast.Show(this, await SpaceErrors.MessageAsync(ex, "投稿加载失败，请重试"));
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                _loading = false;
                UpdateShimmer();
                DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, CheckLoadMore);
            }
        }
    }

    private string EmptyText()
        => AccountService.Profile?.Mid == _context.Mid ? "你还没有投稿视频" : "TA还没有投稿视频";

    // A video of the space: no uploader name (the whole page is the uploader's), 充电专属 as the badge, 合作 as the tag.
    private static VideoCardItem ToItem(SpaceVideo video)
    {
        var card = video.Card;
        return new VideoCardItem(
            card.Bvid,
            card.Aid,
            card.Cid,
            card.Title,
            card.CoverUrl,
            card.Owner.Mid,
            string.Empty,
            null,
            card.Stat.View,
            card.Stat.Danmaku,
            card.DurationSeconds,
            card.PublishedAt,
            RcmdReason: video.IsCooperation ? "合作" : null,
            BadgeText: video.IsChargingOnly ? "充电专属" : null,
            ShowStats: !video.IsViewCountHidden,
            ShowDanmakuCount: video.HasDanmakuCount);
    }

    private void CheckLoadMore()
    {
        if (!IsLoaded || _loading || _failed || _exhausted || _feed.Count == 0)
        {
            return;
        }
        var scroller = _context.Scroller;
        var remaining = scroller.ExtentHeight - scroller.VerticalOffset - scroller.ViewportHeight;
        if (remaining < LoadMoreThreshold)
        {
            _ = LoadMoreAsync();
        }
    }

    private void OnScrollViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        // A failed page is retried once the user scrolls on; layout changes alone do not count.
        if (_failed && _feed.Count > 0 && Math.Abs(_context.Scroller.VerticalOffset - _failedOffset) > RetryScrollDistance)
        {
            _failed = false;
        }
        CheckLoadMore();
    }

    private void UpdateShimmer()
    {
        if (_feed.SkeletonCount > 0 && IsLoaded)
        {
            SkeletonShimmer.Start();
        }
        else
        {
            SkeletonShimmer.Stop();
        }
    }

    #endregion

    #region Placeholder

    private void ShowPlaceholder(string? text, bool canRetry = false)
    {
        Placeholder.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        Repeater.Visibility = text is null ? Visibility.Visible : Visibility.Collapsed;
        Empty.Text = text ?? string.Empty;
        RetryButton.Visibility = canRetry ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnRetryClick(object sender, RoutedEventArgs e) => Reload();

    #endregion
}
