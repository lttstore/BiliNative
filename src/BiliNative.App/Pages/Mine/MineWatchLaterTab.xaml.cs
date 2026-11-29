using BiliNative.App.Controls;
using BiliNative.App.Models;
using BiliNative.App.Pages.Home;
using BiliNative.App.Player;
using BiliNative.App.Services;
using BiliNative.Network;
using BiliNative.Network.Media;
using BiliNative.Network.Models;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace BiliNative.App.Pages.Mine;

/// <summary>
/// 稍后再看 tab: the account's watch-later list as a video grid that loads further pages while scrolling.
/// The page scrolls inside the enclosing <see cref="ScrollViewer"/> of the 我的 page.
/// </summary>
public sealed partial class MineWatchLaterTab : UserControl
{
    private const int PageSize = 20;
    private const double LoadMoreThreshold = 400;
    private const double RetryScrollDistance = 50;

    // Covers top out at 344 DIP wide; 672x378 keeps them sharp up to ~200% scaling.
    private const int CoverWidth = 672;
    private const int CoverHeight = 378;

    private readonly RecommendFeedCollection _feed = new();
    private readonly string _emptyText;
    private CancellationTokenSource? _loadCts;
    private ScrollViewer? _scroller;
    private PlaceholderAction _placeholderAction;
    private int _nextPage = 1;
    private double _failedOffset;
    private bool _loading;
    private bool _failed;
    private bool _exhausted;
    private bool _busy;

    public MineWatchLaterTab()
    {
        InitializeComponent();
        _emptyText = Empty.Text;

        Repeater.ItemsSource = _feed;
        Repeater.ItemTemplate = new VideoCardFactory(
            OnCardInvoked,
            (_, _) => { },
            item => [new BiliMenuItem("移除", () => _ = RemoveAsync(item))],
            showWatchLater: false);

        _feed.CollectionChanged += (_, _) => StateChanged?.Invoke();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += (_, _) => UpdateColumns();
        ThemeBrushes.Track(this, () => SkeletonShimmer.UpdateTheme(this));
    }

    /// <summary>Raised when <see cref="CanAct"/> may have changed.</summary>
    public event Action? StateChanged;

    /// <summary>True when the list has videos and the account is logged in, and no bulk action is running.</summary>
    public bool CanAct => AccountService.IsLoggedIn && !_busy && _feed.Count - _feed.SkeletonCount > 0;

    private enum PlaceholderAction
    {
        None,
        Login,
        Reload,
    }

    #region Lifetime

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AccountService.Changed += OnAccountChanged;
        _scroller = FindScroller(this);
        if (_scroller is not null)
        {
            _scroller.ViewChanged += OnScrollViewChanged;
        }
        SkeletonShimmer.UpdateTheme(this);
        UpdateColumns();
        _ = ReloadAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        AccountService.Changed -= OnAccountChanged;
        if (_scroller is not null)
        {
            _scroller.ViewChanged -= OnScrollViewChanged;
            _scroller = null;
        }
        _loadCts?.Cancel();
        _loading = false;
        SkeletonShimmer.Stop();
    }

    private void OnAccountChanged() => _ = ReloadAsync();

    private static ScrollViewer? FindScroller(DependencyObject element)
    {
        var parent = VisualTreeHelper.GetParent(element);
        while (parent is not null and not ScrollViewer)
        {
            parent = VisualTreeHelper.GetParent(parent);
        }
        return parent as ScrollViewer;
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

    private async Task ReloadAsync()
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        _failed = false;
        _exhausted = false;
        _nextPage = 1;

        if (!AccountService.IsLoggedIn)
        {
            _loading = false;
            _feed.ResetToSkeletons(0);
            UpdateShimmer();
            UpdatePlaceholder();
            return;
        }

        _feed.ResetToSkeletons(PageSize);
        UpdateShimmer();
        UpdatePlaceholder();
        await LoadPageAsync(0, PageSize, cts);
    }

    private async Task LoadMoreAsync()
    {
        var cts = _loadCts ??= new CancellationTokenSource();
        var start = _feed.Count;
        _feed.AppendSkeletons(PageSize);
        UpdateShimmer();
        await LoadPageAsync(start, PageSize, cts);
    }

    // The pending skeletons are the tail of the grid; cards removed while the page loads shift them up.
    private int PendingStart(int start, int count) => Math.Clamp(_feed.Count - count, 0, start);

    private async Task LoadPageAsync(int start, int count, CancellationTokenSource cts)
    {
        _loading = true;
        try
        {
            var page = await App.Bili.Account.GetWatchLaterAsync(_nextPage, PageSize, cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }
            var known = _feed.OfType<VideoCardItem>().Select(card => card.Aid).ToHashSet();
            var items = page.Items.Where(item => !known.Contains(item.Aid)).Select(ToCardItem).ToList();
            _exhausted = page.Items.Count == 0 || _nextPage * PageSize >= page.Count;
            _nextPage++;
            _feed.ResolveSkeletons(PendingStart(start, count), count, items);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested)
            {
                AppLog.Write("watch-later", $"loading page {_nextPage} failed: {ex.Message}");
                _failed = true;
                _failedOffset = _scroller?.VerticalOffset ?? 0;
                _feed.RemoveSkeletons(PendingStart(start, count), count);
                var message = await ApiErrors.FailureMessageAsync(ex, "加载失败，请重试");
                BiliToast.Show(this, message);
            }
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                _loading = false;
                UpdateShimmer();
                UpdatePlaceholder();
                DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, CheckLoadMore);
            }
        }
    }

    private void CheckLoadMore()
    {
        if (_loading || _failed || _exhausted || _scroller is null || _feed.Count == 0 || !AccountService.IsLoggedIn)
        {
            return;
        }
        var remaining = _scroller.ExtentHeight - _scroller.VerticalOffset - _scroller.ViewportHeight;
        if (remaining < LoadMoreThreshold)
        {
            _ = LoadMoreAsync();
        }
    }

    private void OnScrollViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        // A failed page is retried once the user scrolls on; layout changes alone do not count.
        if (_failed && _scroller is not null && Math.Abs(_scroller.VerticalOffset - _failedOffset) > RetryScrollDistance)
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

    private static VideoCardItem ToCardItem(WatchLaterItem item) => new(
        Bvid: item.Bvid,
        Aid: item.Aid,
        Cid: item.Cid,
        Title: item.Title,
        CoverUrl: BiliImageUrl.Resize(item.CoverUrl, CoverWidth, CoverHeight, BiliImageFormat.Jpeg),
        OwnerMid: item.Owner.Mid,
        OwnerName: item.Owner.Name,
        OwnerFace: item.Owner.FaceUrl,
        PlayCount: item.Stat.View,
        DanmakuCount: item.Stat.Danmaku,
        DurationSeconds: item.DurationSeconds,
        PubDate: item.PublishedAt,
        BadgeText: WatchProgressBadge.Format(item.ProgressSeconds));

    #endregion

    #region Placeholder

    private void UpdatePlaceholder()
    {
        if (AccountService.IsLoggedIn && (_loading || _feed.Count > 0))
        {
            Placeholder.Visibility = Visibility.Collapsed;
            return;
        }

        Placeholder.Visibility = Visibility.Visible;
        if (!AccountService.IsLoggedIn)
        {
            ShowPlaceholder("登录后即可查看稍后再看列表", PlaceholderAction.Login, "立即登录");
        }
        else if (_failed)
        {
            ShowPlaceholder("加载失败，请稍后重试", PlaceholderAction.Reload, "重新加载");
        }
        else
        {
            ShowPlaceholder(_emptyText, PlaceholderAction.None, null);
        }
    }

    private void ShowPlaceholder(string text, PlaceholderAction action, string? actionText)
    {
        Empty.Text = text;
        _placeholderAction = action;
        ActionButton.Visibility = action == PlaceholderAction.None ? Visibility.Collapsed : Visibility.Visible;
        ActionText.Text = actionText ?? string.Empty;
    }

    private async void OnActionClick(object sender, RoutedEventArgs e)
    {
        switch (_placeholderAction)
        {
            case PlaceholderAction.Login:
                // A successful login raises AccountService.Changed, which reloads the list.
                await AccountService.RequireLoginAsync(this);
                break;
            case PlaceholderAction.Reload:
                await ReloadAsync();
                break;
        }
    }

    #endregion

    #region Actions

    private static void OnCardInvoked(VideoCardItem item)
        => PlayerWindowManager.Open(new PlayerLaunchRequest(item.Bvid, item.Cid, item.Title, item.CoverUrl));

    /// <summary>Opens the first video of the list.</summary>
    public void PlayAll()
    {
        if (_feed.OfType<VideoCardItem>().FirstOrDefault() is { } first)
        {
            OnCardInvoked(first);
        }
    }

    private async Task RemoveAsync(VideoCardItem item)
    {
        var error = await WatchLaterList.RemoveAsync(item.Aid);
        if (error is not null)
        {
            BiliToast.Show(this, error);
            return;
        }
        _feed.RemoveCards(card => card.Aid == item.Aid);
        BiliToast.Show(this, "已从稍后再看列表中移除");
        AfterRemoval();
    }

    // Removing the last loaded card must not leave an empty grid while the server still has further pages.
    private void AfterRemoval()
    {
        if (_feed.Count - _feed.SkeletonCount == 0 && !_loading && !_exhausted)
        {
            _ = ReloadAsync();
            return;
        }
        UpdatePlaceholder();
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, CheckLoadMore);
    }

    /// <summary>Empties the list after the user confirmed.</summary>
    public async Task ClearAsync()
    {
        if (!CanAct || !await BiliDialog.ConfirmAsync(this, "确认清空稍后再看列表吗？", "清空"))
        {
            return;
        }
        await RunBulkAsync(
            async () =>
            {
                await App.Bili.Account.ClearWatchLaterAsync();
                WatchLaterList.ForgetAll();
            },
            "已清空稍后再看列表",
            "清空失败，请重试");
    }

    /// <summary>Removes the watched videos after the user confirmed, then reloads the list.</summary>
    public async Task RemoveWatchedAsync()
    {
        if (!CanAct || !await BiliDialog.ConfirmAsync(this, "确认删除已观看的视频吗？", "删除"))
        {
            return;
        }
        await RunBulkAsync(
            async () =>
            {
                var watched = _feed.OfType<VideoCardItem>().Where(card => card.BadgeText == WatchProgressBadge.Watched).Select(card => card.Aid).ToList();
                await App.Bili.Account.RemoveWatchedWatchLaterAsync();
                foreach (var aid in watched)
                {
                    WatchLaterList.Forget(aid);
                }
            },
            "已删除已观看的视频",
            "删除失败，请重试");
    }

    private async Task RunBulkAsync(Func<Task> action, string success, string failure)
    {
        _busy = true;
        StateChanged?.Invoke();
        try
        {
            await action();
            BiliToast.Show(this, success);
            await ReloadAsync();
        }
        catch (Exception ex) when (ex is BiliApiException or HttpRequestException or TaskCanceledException)
        {
            BiliToast.Show(this, await ApiErrors.FailureMessageAsync(ex, failure));
        }
        finally
        {
            _busy = false;
            StateChanged?.Invoke();
        }
    }

    #endregion
}
