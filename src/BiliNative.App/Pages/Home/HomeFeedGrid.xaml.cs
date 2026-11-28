using BiliNative.App.Controls;
using BiliNative.App.Models;
using BiliNative.App.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace BiliNative.App.Pages.Home;

/// <summary>One page of a <see cref="HomeFeedGrid"/> list; <paramref name="Exhausted"/> when no further page follows.</summary>
internal sealed record HomeGridPage(IReadOnlyList<object> Items, bool Exhausted);

/// <summary>Loads the pages of one list in order; every call returns the next page and throws when it cannot be loaded.</summary>
internal delegate Task<HomeGridPage> HomeGridPager(CancellationToken cancellationToken);

/// <summary>
/// Card grid of the home 直播 / 热门 / 追番 / 影视 tabs: skeletons, scroll-driven page loading, failure retry, empty state
/// and an end-of-list line. The pages come from the <see cref="HomeGridPager"/> passed to <see cref="Load"/>; the grid
/// scrolls inside the enclosing <see cref="ScrollViewer"/> of its page and only loads further pages while visible.
/// </summary>
internal sealed partial class HomeFeedGrid : UserControl
{
    private const double LoadMoreThreshold = 400;
    private const double RetryScrollDistance = 50;

    // The shimmer animation is shared, so it runs while any grid shows skeletons.
    private static readonly HashSet<HomeFeedGrid> Shimmering = [];

    private readonly RecommendFeedCollection _feed = new();
    private readonly HomeCardFactory _factory = new();
    private readonly string _emptyText;
    private CancellationTokenSource? _loadCts;
    private Func<HomeGridPager>? _pagerFactory;
    private HomeGridPager? _pager;
    private ScrollViewer? _scroller;
    private double _failedOffset;
    private bool _loading;
    private bool _failed;
    private bool _exhausted;

    public HomeFeedGrid()
    {
        InitializeComponent();
        _emptyText = Empty.Text;
        Repeater.ItemsSource = _feed;
        Repeater.ItemTemplate = _factory;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += (_, _) => UpdateColumns();
        ActualThemeChanged += (_, _) => SkeletonShimmer.UpdateTheme(this);
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => OnVisibilityChanged());
    }

    /// <summary>Column count for a window width; <see cref="Breakpoints.VideoGrid"/> by default.</summary>
    public Func<double, int> ColumnRule { get; set; } = Breakpoints.VideoGrid;

    public double ColumnSpacing
    {
        get => GridLayout.ColumnSpacing;
        set => GridLayout.ColumnSpacing = value;
    }

    public double RowSpacing
    {
        get => GridLayout.RowSpacing;
        set
        {
            GridLayout.RowSpacing = value;
            EndLabel.Margin = new Thickness(0, value, 0, 0);
        }
    }

    /// <summary>Skeletons shown while a page loads.</summary>
    public int SkeletonCount { get; set; } = 20;

    /// <summary>Line under the last card once the list is complete; empty shows none.</summary>
    public string EndText { get; set; } = string.Empty;

    /// <summary>Name of the list in log lines.</summary>
    public string LogName { get; set; } = "home";

    /// <summary>Whether a list has been requested since the grid was created.</summary>
    public bool HasList => _pagerFactory is not null;

    /// <summary>Discards the shown cards and loads the list of <paramref name="pagerFactory"/> from its first page.</summary>
    /// <param name="skeletonShape">Shape of the skeletons; null for video skeletons.</param>
    public void Load(Func<HomeGridPager> pagerFactory, MediaCardShape? skeletonShape)
    {
        _pagerFactory = pagerFactory;
        _factory.SkeletonShape = skeletonShape;
        Reload();
    }

    /// <summary>Loads the current list again from its first page.</summary>
    public void Reload() => _ = ReloadAsync();

    #region Lifetime

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _scroller = FindScroller(this);
        if (_scroller is not null)
        {
            _scroller.ViewChanged += OnScrollViewChanged;
        }
        SkeletonShimmer.UpdateTheme(this);
        UpdateColumns();
        UpdateShimmer();
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, CheckLoadMore);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_scroller is not null)
        {
            _scroller.ViewChanged -= OnScrollViewChanged;
            _scroller = null;
        }
        Shimmering.Remove(this);
        if (Shimmering.Count == 0)
        {
            SkeletonShimmer.Stop();
        }
    }

    private void OnVisibilityChanged()
    {
        UpdateShimmer();
        if (Visibility == Visibility.Visible)
        {
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, CheckLoadMore);
        }
    }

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
            GridLayout.Columns = ColumnRule(XamlRoot.Size.Width);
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
        _pager = _pagerFactory?.Invoke();
        if (_pager is null)
        {
            _loading = false;
            _feed.ResetToSkeletons(0);
            UpdateShimmer();
            UpdatePlaceholder();
            return;
        }

        _feed.ResetToSkeletons(SkeletonCount);
        UpdateShimmer();
        UpdatePlaceholder();
        await LoadPageAsync(0, SkeletonCount, cts);
    }

    private async Task LoadMoreAsync()
    {
        var cts = _loadCts ??= new CancellationTokenSource();
        var start = _feed.Count;
        _feed.AppendSkeletons(SkeletonCount);
        UpdateShimmer();
        await LoadPageAsync(start, SkeletonCount, cts);
    }

    private async Task LoadPageAsync(int start, int count, CancellationTokenSource cts)
    {
        _loading = true;
        UpdatePlaceholder();
        try
        {
            var page = await _pager!(cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }
            _exhausted = page.Exhausted || page.Items.Count == 0;
            _feed.ResolveSkeletons(start, count, page.Items);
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
                _feed.RemoveSkeletons(start, count);

                // The first page reports its failure in the placeholder; later pages report it in a toast.
                if (_feed.Count > 0)
                {
                    var message = await ApiErrors.FailureMessageAsync(ex, "加载失败，请重试");
                    BiliToast.Show(this, message);
                }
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
        if (_loading || _failed || _exhausted || _pager is null || _scroller is null || _feed.Count == 0
            || Visibility != Visibility.Visible || !IsLoaded)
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
        // A failed further page is retried once the user scrolls on; layout changes alone do not count.
        if (_failed && _feed.Count > 0 && _scroller is not null
            && Math.Abs(_scroller.VerticalOffset - _failedOffset) > RetryScrollDistance)
        {
            _failed = false;
        }
        CheckLoadMore();
    }

    private void UpdateShimmer()
    {
        if (_feed.SkeletonCount > 0 && IsLoaded && Visibility == Visibility.Visible)
        {
            Shimmering.Add(this);
            SkeletonShimmer.Start();
            return;
        }
        if (Shimmering.Remove(this) && Shimmering.Count == 0)
        {
            SkeletonShimmer.Stop();
        }
    }

    #endregion

    private void UpdatePlaceholder()
    {
        var showEnd = _exhausted && !_loading && _feed.Count > 0 && EndText.Length > 0;
        EndLabel.Text = EndText;
        EndLabel.Visibility = showEnd ? Visibility.Visible : Visibility.Collapsed;

        if (_loading || _feed.Count > 0 || _pager is null)
        {
            Placeholder.Visibility = Visibility.Collapsed;
            return;
        }
        Placeholder.Visibility = Visibility.Visible;
        Empty.Text = _failed ? "加载失败，请稍后重试" : _emptyText;
        ActionButton.Visibility = _failed ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnRetryClick(object sender, RoutedEventArgs e) => Reload();
}
