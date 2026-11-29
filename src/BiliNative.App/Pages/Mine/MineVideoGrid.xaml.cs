using BiliNative.App.Controls;
using BiliNative.App.Models;
using BiliNative.App.Pages.Home;
using BiliNative.App.Player;
using BiliNative.App.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace BiliNative.App.Pages.Mine;

/// <summary>One page of a <see cref="MineVideoGrid"/> list; <paramref name="Exhausted"/> when no further page follows.</summary>
internal sealed record MineGridPage(IReadOnlyList<VideoCardItem> Items, bool Exhausted);

/// <summary>Loads the pages of one list in order; every call returns the next page and throws when it cannot be loaded.</summary>
internal delegate Task<MineGridPage> MineGridPager(CancellationToken cancellationToken);

/// <summary>
/// Video grid of the 我的 list tabs: login placeholder, skeletons, scroll-driven page loading, failure retry and
/// empty state. The pages come from the <see cref="MineGridPager"/> that <see cref="PagerFactory"/> creates for
/// every reload. The grid scrolls inside the enclosing <see cref="ScrollViewer"/> of the 我的 page.
/// </summary>
internal sealed partial class MineVideoGrid : UserControl
{
    private const int PageSize = 20;
    private const double LoadMoreThreshold = 400;
    private const double RetryScrollDistance = 50;

    private readonly RecommendFeedCollection _feed = new();
    private CancellationTokenSource? _loadCts;
    private MineGridPager? _pager;
    private ScrollViewer? _scroller;
    private PlaceholderAction _placeholderAction;
    private readonly string _defaultEmptyText;
    private string _emptyText;
    private double _failedOffset;
    private bool _loading;
    private bool _failed;
    private bool _exhausted;

    public MineVideoGrid()
    {
        InitializeComponent();
        _defaultEmptyText = _emptyText = Empty.Text;

        Repeater.ItemsSource = _feed;
        Repeater.ItemTemplate = new VideoCardFactory(
            item => PlayerWindowManager.Open(new PlayerLaunchRequest(item.Bvid, item.Cid, item.Title, item.CoverUrl)),
            (_, _) => { },
            item => MenuItems?.Invoke(item) ?? [],
            showWatchLater: false);

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += (_, _) => UpdateColumns();
        ThemeBrushes.Track(this, () => SkeletonShimmer.UpdateTheme(this));
    }

    /// <summary>Creates the pager of a fresh load of the list.</summary>
    public Func<MineGridPager>? PagerFactory { get; set; }

    /// <summary>Items of the more menu of a card.</summary>
    public Func<VideoCardItem, IReadOnlyList<BiliMenuItem>>? MenuItems { get; set; }

    /// <summary>Name of the list in log lines.</summary>
    public string LogName { get; set; } = "list";

    /// <summary>Shown in place of the grid for a logged-out account.</summary>
    public string LoginText { get; set; } = string.Empty;

    /// <summary>Shown in place of the grid when the list is empty; null restores the default text.</summary>
    public string? EmptyText
    {
        get => _emptyText;
        set
        {
            _emptyText = value ?? _defaultEmptyText;
            UpdatePlaceholder();
        }
    }

    private enum PlaceholderAction
    {
        None,
        Login,
        Reload,
    }

    /// <summary>Discards the loaded cards and loads the list again from its first page.</summary>
    public void Reload() => _ = ReloadAsync();

    /// <summary>Removes the loaded cards matching <paramref name="match"/>.</summary>
    public void RemoveCards(Predicate<VideoCardItem> match)
    {
        _feed.RemoveCards(match);

        // Removing the last loaded card must not leave an empty grid while the server still has further pages.
        if (_feed.Count - _feed.SkeletonCount == 0 && !_loading && !_exhausted && !_failed)
        {
            Reload();
            return;
        }
        UpdatePlaceholder();
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, CheckLoadMore);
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
        Reload();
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

    private void OnAccountChanged() => Reload();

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
        _pager = null;

        if (!AccountService.IsLoggedIn || PagerFactory is null)
        {
            _loading = false;
            _feed.ResetToSkeletons(0);
            UpdateShimmer();
            UpdatePlaceholder();
            return;
        }

        _pager = PagerFactory();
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
            var page = await _pager!(cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }
            var known = _feed.OfType<VideoCardItem>().Select(card => card.Aid).ToHashSet();
            var items = page.Items.Where(item => known.Add(item.Aid)).ToList();
            _exhausted = page.Exhausted;
            _feed.ResolveSkeletons(PendingStart(start, count), count, items);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested)
            {
                AppLog.Write(LogName, $"loading a page failed: {ex.Message}");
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
            ShowPlaceholder(LoginText, PlaceholderAction.Login, "立即登录");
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
}
