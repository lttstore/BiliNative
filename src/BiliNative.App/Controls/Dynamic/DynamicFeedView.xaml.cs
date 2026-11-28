using System.Collections.ObjectModel;
using BiliNative.App.Services;
using BiliNative.Network.Models;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace BiliNative.App.Controls.Dynamic;

/// <summary>
/// Loads one page of a dynamic feed. <paramref name="offset"/> is null for the first page and otherwise the
/// <see cref="DynamicFeedPage.Offset"/> of the page before; the call throws when the page cannot be loaded.
/// </summary>
internal delegate Task<DynamicFeedPage> DynamicPageLoader(string? offset, CancellationToken cancellationToken);

/// <summary>
/// Column of dynamic cards with skeletons, scroll-driven page loading, failure retry, an empty state and an end-of-list
/// line. The pages come from the <see cref="DynamicPageLoader"/> passed to <see cref="Load"/>, so the same view shows the
/// following feed or a user's space feed. It has no scroller of its own: it loads further pages as the enclosing
/// <see cref="ScrollViewer"/> nears its end, and only while visible.
/// </summary>
internal sealed partial class DynamicFeedView : UserControl
{
    private const double LoadMoreThreshold = 600;
    private const double RetryScrollDistance = 50;
    private const int FirstSkeletonCount = 3;
    private const int MoreSkeletonCount = 2;

    // The shimmer animation is shared, so it runs while any view shows skeletons.
    private static readonly HashSet<DynamicFeedView> Shimmering = [];

    private readonly ObservableCollection<object> _items = [];
    private readonly HashSet<string> _ids = [];
    private CancellationTokenSource? _loadCts;
    private DynamicPageLoader? _loader;
    private ScrollViewer? _scroller;
    private string? _offset;
    private double _failedOffset;
    private int _skeletons;
    private bool _loading;
    private bool _failed;
    private bool _exhausted;

    public DynamicFeedView()
    {
        InitializeComponent();
        Repeater.ItemsSource = _items;
        Repeater.ItemTemplate = new DynamicCardFactory();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += (_, _) => SkeletonShimmer.UpdateTheme(this);
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => OnVisibilityChanged());
    }

    /// <summary>Text of the empty state when the first page holds no dynamic.</summary>
    public string EmptyText { get; set; } = "还没有动态";

    /// <summary>Line under the last card once the feed is complete; empty shows none.</summary>
    public string EndText { get; set; } = "没有更多动态了";

    /// <summary>Name of the feed in log lines.</summary>
    public string LogName { get; set; } = "dynamic";

    /// <summary>Whether a feed has been requested since the view was created or last cleared.</summary>
    public bool HasFeed => _loader is not null;

    /// <summary>Discards the shown cards and loads the feed of <paramref name="loader"/> from its first page.</summary>
    public void Load(DynamicPageLoader loader)
    {
        _loader = loader;
        Reload();
    }

    /// <summary>Loads the current feed again from its first page.</summary>
    public void Reload() => _ = ReloadAsync();

    /// <summary>Stops loading and removes every card, the placeholder included.</summary>
    public void Clear()
    {
        _loadCts?.Cancel();
        _loadCts = null;
        _loader = null;
        _loading = false;
        ResetItems(0);
        UpdateShimmer();
        UpdatePlaceholder();
    }

    #region Lifetime

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _scroller = FindScroller(this);
        if (_scroller is not null)
        {
            _scroller.ViewChanged += OnScrollViewChanged;
        }
        SkeletonShimmer.UpdateTheme(this);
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

    #endregion

    #region Loading

    private async Task ReloadAsync()
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        _failed = false;
        _exhausted = false;
        _offset = null;
        _ids.Clear();
        if (_loader is null)
        {
            Clear();
            return;
        }
        ResetItems(FirstSkeletonCount);
        UpdateShimmer();
        await LoadPageAsync(cts);
    }

    private async Task LoadMoreAsync()
    {
        var cts = _loadCts ??= new CancellationTokenSource();
        AddSkeletons(MoreSkeletonCount);
        UpdateShimmer();
        await LoadPageAsync(cts);
    }

    private async Task LoadPageAsync(CancellationTokenSource cts)
    {
        _loading = true;
        UpdatePlaceholder();
        try
        {
            var page = await _loader!(_offset, cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }
            var fresh = page.Items.Where(item => item.Id.Length == 0 || _ids.Add(item.Id)).Select(item => new DynamicEntry(item)).ToList();
            _offset = page.Offset;
            // A page without anything new ends the feed even when the server reports more, so it cannot loop.
            _exhausted = !page.HasMore || page.Offset is null || fresh.Count == 0;
            RemoveSkeletons();
            foreach (var entry in fresh)
            {
                _items.Add(entry);
            }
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
                RemoveSkeletons();

                // The first page reports its failure in the placeholder; later pages report it in a toast.
                var message = await ApiErrors.FailureMessageAsync(ex, "加载失败，请重试");
                if (_items.Count > 0 && !cts.IsCancellationRequested)
                {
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
        if (_loading || _failed || _exhausted || _loader is null || _scroller is null || _items.Count == 0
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
        if (_failed && _items.Count > 0 && _scroller is not null
            && Math.Abs(_scroller.VerticalOffset - _failedOffset) > RetryScrollDistance)
        {
            _failed = false;
        }
        CheckLoadMore();
    }

    private void ResetItems(int skeletons)
    {
        _items.Clear();
        _skeletons = 0;
        AddSkeletons(skeletons);
    }

    private void AddSkeletons(int count)
    {
        for (var i = 0; i < count; i++)
        {
            _items.Add(SkeletonItem.Instance);
        }
        _skeletons += count;
    }

    // Skeletons are always the tail of the list.
    private void RemoveSkeletons()
    {
        for (; _skeletons > 0; _skeletons--)
        {
            _items.RemoveAt(_items.Count - 1);
        }
    }

    private void UpdateShimmer()
    {
        if (_skeletons > 0 && IsLoaded && Visibility == Visibility.Visible)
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
        var cards = _items.Count - _skeletons;
        var showEnd = _exhausted && !_loading && cards > 0 && EndText.Length > 0;
        EndLabel.Text = EndText;
        EndLabel.Visibility = showEnd ? Visibility.Visible : Visibility.Collapsed;

        if (_loading || cards > 0 || _loader is null)
        {
            Placeholder.Visibility = Visibility.Collapsed;
            return;
        }
        Placeholder.Visibility = Visibility.Visible;
        Empty.Text = _failed ? "加载失败，请稍后重试" : EmptyText;
        ActionButton.Visibility = _failed ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnRetryClick(object sender, RoutedEventArgs e) => Reload();
}

/// <summary>Element factory of <see cref="DynamicFeedView"/>: pools dynamic cards and skeletons separately.</summary>
internal sealed class DynamicCardFactory : IElementFactory
{
    private readonly Stack<DynamicCard> _cards = new();
    private readonly Stack<DynamicCardSkeleton> _skeletons = new();

    public UIElement GetElement(ElementFactoryGetArgs args)
    {
        if (args.Data is DynamicEntry entry)
        {
            var card = _cards.TryPop(out var pooled) ? pooled : new DynamicCard();
            card.Bind(entry);
            return card;
        }
        return _skeletons.TryPop(out var skeleton) ? skeleton : new DynamicCardSkeleton();
    }

    public void RecycleElement(ElementFactoryRecycleArgs args)
    {
        switch (args.Element)
        {
            case DynamicCard card:
                card.Unbind();
                _cards.Push(card);
                break;
            case DynamicCardSkeleton skeleton:
                _skeletons.Push(skeleton);
                break;
        }
    }
}
