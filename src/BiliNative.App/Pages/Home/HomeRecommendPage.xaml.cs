using System.Numerics;
using Windows.UI;
using BiliNative.App.Controls;
using BiliNative.App.Models;
using BiliNative.App.Player;
using BiliNative.App.Services;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace BiliNative.App.Pages.Home;

/// <summary>Home 推荐 tab: infinite video grid with skeleton placeholders and floating refresh / back-to-top buttons.</summary>
public sealed partial class HomeRecommendPage : Page
{
    private const int BatchSize = 30;
    private const double LoadMoreThreshold = 400;

    private readonly RecommendFeedCollection _feed = new();
    private readonly RotateTransform _spin = new();
    private readonly Storyboard _spinBoard = new();
    private CancellationTokenSource? _loadCts;
    private bool _started;
    private bool _loading;
    private bool _failed;
    private bool _exhausted;
    private bool _atTop = true;

    public HomeRecommendPage()
    {
        InitializeComponent();

        Repeater.ItemsSource = _feed;
        Repeater.ItemTemplate = new VideoCardFactory(OnCardInvoked, OnCardDismissed);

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

        Loaded += OnLoaded;
        Unloaded += (_, _) => SkeletonShimmer.Stop();
        SizeChanged += (_, _) => UpdateColumns();
        ActualThemeChanged += (_, _) => SkeletonShimmer.UpdateTheme(this);
    }

    /// <summary>Source of the recommendation feed; replace it before the page is first shown.</summary>
    public static IRecommendFeedSource FeedSource { get; set; } = new LiveRecommendFeedSource(App.Bili);

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SkeletonShimmer.UpdateTheme(this);
        UpdateColumns();
        if (!_started)
        {
            _started = true;
            _ = ReloadAsync();
        }
        UpdateShimmer();
    }

    private void UpdateColumns()
    {
        if (XamlRoot is null)
        {
            return;
        }
        GridLayout.Columns = Breakpoints.VideoGrid(XamlRoot.Size.Width);
    }

    private void OnCardInvoked(VideoCardItem item)
        => PlayerWindowManager.Open(new PlayerLaunchRequest(item.Bvid, item.Cid, item.Title, item.CoverUrl));

    private void OnCardDismissed(VideoCardItem item, bool wholeOwner)
    {
        _feed.RemoveCards(card => wholeOwner ? card.OwnerMid == item.OwnerMid : ReferenceEquals(card, item));
        BiliToast.Show(this, wholeOwner ? "已移除该UP主的视频" : "已移除该视频");
    }

    private async Task ReloadAsync()
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        _failed = false;
        _exhausted = false;
        Placeholder.Visibility = Visibility.Collapsed;
        _feed.ResetToSkeletons(BatchSize);
        Scroller.ChangeView(null, 0, null, true);
        UpdateShimmer();
        await LoadBatchAsync(true, 0, BatchSize, cts);
    }

    private async Task LoadMoreAsync()
    {
        var cts = _loadCts ??= new CancellationTokenSource();
        var start = _feed.Count;
        _feed.AppendSkeletons(BatchSize);
        UpdateShimmer();
        await LoadBatchAsync(false, start, BatchSize, cts);
    }

    // The pending skeletons are the tail of the feed; cards dismissed while the batch loads shift them up.
    private int PendingStart(int start, int count) => Math.Clamp(_feed.Count - count, 0, start);

    private async Task LoadBatchAsync(bool refresh, int start, int count, CancellationTokenSource cts)
    {
        _loading = true;
        try
        {
            var items = await FeedSource.LoadAsync(refresh, cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }
            _exhausted = items.Count == 0;
            _feed.ResolveSkeletons(PendingStart(start, count), count, items);
            if (App.MainWindow is { IsSplashShown: true })
            {
                _ = DismissSplashWhenCoversReadyAsync();
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested)
            {
                AppLog.Write("recommend", $"loading a batch failed: {ex.Message}");
                App.MainWindow?.DismissSplash();
                _failed = true;
                _feed.RemoveSkeletons(PendingStart(start, count), count);

                // The first batch reports its failure in the placeholder; later batches report it in a toast.
                if (_feed.Count == 0)
                {
                    Placeholder.Visibility = Visibility.Visible;
                }
                else
                {
                    BiliToast.Show(this, await ApiErrors.FailureMessageAsync(ex, "加载失败，请重试"));
                }
            }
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

    /// <summary>The startup splash stays until the covers of the cards on the first screen have loaded or failed.</summary>
    private async Task DismissSplashWhenCoversReadyAsync()
    {
        Repeater.UpdateLayout();
        var viewport = Scroller.ViewportHeight;
        var covers = new List<Task>();
        for (var i = 0; i < _feed.Count; i++)
        {
            if (Repeater.TryGetElement(i) is VideoCard card && card.ActualOffset.Y < viewport)
            {
                covers.Add(card.CoverSettled);
            }
        }
        await Task.WhenAll(covers);
        App.MainWindow?.DismissSplash();
    }

    private void CheckLoadMore()
    {
        if (_loading || _failed || _exhausted || !_started)
        {
            return;
        }
        var remaining = Scroller.ExtentHeight - Scroller.VerticalOffset - Scroller.ViewportHeight;
        if (remaining < LoadMoreThreshold)
        {
            _ = LoadMoreAsync();
        }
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

    private void OnScrollViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        var atTop = Scroller.VerticalOffset < 1;
        if (atTop != _atTop)
        {
            _atTop = atTop;
            TopHost.Visibility = atTop ? Visibility.Collapsed : Visibility.Visible;
            FloatPanel.Margin = new Thickness(0, 0, 20, atTop ? 80 : 30);
        }
        CheckLoadMore();
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => Refresh();

    private void OnRefreshAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        Refresh();
    }

    private void Refresh()
    {
        _spinBoard.Begin();
        _ = ReloadAsync();
    }

    private void OnBackToTopClick(object sender, RoutedEventArgs e)
        => Scroller.ChangeView(null, 0, null, false);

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
}
