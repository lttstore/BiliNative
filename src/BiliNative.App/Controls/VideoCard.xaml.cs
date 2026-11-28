using BiliNative.App.Services;
using System.Globalization;
using System.Numerics;
using BiliNative.App.Models;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;

namespace BiliNative.App.Controls;

/// <summary>Feed video card (`bili-video-card`): cover with stats, two-line title, uploader row.</summary>
/// <remarks>
/// Hovering anywhere on the card shows the more button. Hovering the cover itself fades the stats strip out, shows the
/// watch-later button, zooms the cover to 1.05 once the pointer has rested for <see cref="ZoomDelay"/>, and after
/// <see cref="PreviewDelay"/> covers the image with a muted inline preview (<see cref="VideoCardPreview"/>).
/// The cover hit test uses the cover's layout rectangle, so the zoomed overflow never counts as the cover.
/// Leaving the cover ends the cover hover; leaving the card, recycling, scrolling or deactivating the window ends both.
/// The uploader row opens the uploader's space instead of the video; without an uploader name it is plain text.
/// </remarks>
internal sealed partial class VideoCard : UserControl
{
    private const float HoverScale = 1.05f;
    private const float PreviewIconOpacity = 0.7f;
    private const double UnavailableOpacity = 0.5;
    // Long enough that a pointer sweeping across the grid does not make covers jump, short enough to feel immediate.
    private static readonly TimeSpan ZoomDelay = TimeSpan.FromMilliseconds(40);
    private static readonly TimeSpan PreviewDelay = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan HoverTransition = TimeSpan.FromMilliseconds(140);
    private static readonly TimeSpan HoverReturn = TimeSpan.FromMilliseconds(110);

    private readonly ImageBrush _coverBrush = new() { Stretch = Stretch.UniformToFill };
    private readonly ImageBrush _previewBrush = new() { Stretch = Stretch.UniformToFill };
    private readonly Compositor _compositor;
    private readonly Visual _coverVisual;
    private readonly Visual _statsVisual;
    private readonly Visual _previewVisual;
    private readonly Visual _previewIconVisual;
    private readonly CompositionEasingFunction _ease;
    private readonly CompositionEasingFunction _linear;
    private readonly DispatcherQueueTimer _zoomTimer;
    private readonly DispatcherQueueTimer _previewTimer;
    private readonly ColorTransition _titleColor = new(default);
    private VideoCardMetrics? _metrics;
    private VideoCardItem? _item;
    private string? _boundCoverUrl;
    private int _decodeWidth;
    private TaskCompletionSource? _coverLoad;
    private bool _cardHovered;
    private bool _coverHovered;
    private bool _menuOpen;
    private bool _titleHovered;

    public VideoCard()
    {
        InitializeComponent();
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Hand);
        CoverImage.Background = _coverBrush;
        PreviewImage.Background = _previewBrush;
        MoreButton.PointerEntered += (_, _) => MoreBackground.Background = ThemeBrushes.Get(this, "GraphBgThickBrush");
        MoreButton.PointerExited += (_, _) => MoreBackground.Background = null;

        // The more button stays while its menu is open, since moving onto the menu leaves the card.
        var menu = new BiliMenu(MoreButton, MenuTrigger.Hover, GetMenuItems, 142);
        menu.OpenChanged += open =>
        {
            _menuOpen = open;
            if (!open && !_cardHovered)
            {
                HideMoreButton();
            }
        };

        // Buttons inside the card mark pointer events handled; the card still has to track the pointer over them.
        var moved = new PointerEventHandler(OnPointerMoved);
        Root.AddHandler(PointerEnteredEvent, moved, true);
        Root.AddHandler(PointerMovedEvent, moved, true);
        Root.AddHandler(PointerExitedEvent, new PointerEventHandler(OnPointerExited), true);
        Root.AddHandler(PointerCanceledEvent, new PointerEventHandler(OnPointerCanceled), true);

        _coverVisual = ElementCompositionPreview.GetElementVisual(CoverHost);
        _statsVisual = ElementCompositionPreview.GetElementVisual(StatsBar);
        _previewVisual = ElementCompositionPreview.GetElementVisual(PreviewImage);
        _previewIconVisual = ElementCompositionPreview.GetElementVisual(PreviewIcon);
        _compositor = _coverVisual.Compositor;
        _ease = _compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.7f), new Vector2(0.2f, 1f));
        _linear = _compositor.CreateLinearEasingFunction();
        CoverHost.SizeChanged += (_, e) => _coverVisual.CenterPoint = new Vector3((float)e.NewSize.Width / 2, (float)e.NewSize.Height / 2, 0);

        var dispatcher = DispatcherQueue.GetForCurrentThread();
        _zoomTimer = dispatcher.CreateTimer();
        _zoomTimer.Interval = ZoomDelay;
        _zoomTimer.IsRepeating = false;
        _zoomTimer.Tick += (_, _) => AnimateZoom(HoverScale);
        _previewTimer = dispatcher.CreateTimer();
        _previewTimer.Interval = PreviewDelay;
        _previewTimer.IsRepeating = false;
        _previewTimer.Tick += (_, _) => StartPreview();

        // The title uses its own brush only while it differs from the theme text colour.
        _titleColor.Completed += (_, _) =>
        {
            if (!_titleHovered)
            {
                TitleText.ClearValue(TextBlock.ForegroundProperty);
            }
        };

        // Scrolling moves the card away from the pointer without a pointer event, so a viewport change ends the hover.
        EffectiveViewportChanged += (_, _) => EndHover();
        Unloaded += (_, _) => ResetHover();
    }

    /// <summary>Raised when the card is clicked.</summary>
    public event Action<VideoCardItem>? Invoked;

    /// <summary>The viewer dismissed the card from its menu; true when every video of its uploader should go.</summary>
    public event Action<VideoCardItem, bool>? Dismissed;

    /// <summary>Items of the more menu for a card; null keeps the feed menu (内容不感兴趣 / 不想看此UP主).</summary>
    public Func<VideoCardItem, IReadOnlyList<BiliMenuItem>>? MenuItems { get; set; }

    /// <summary>Whether hovering the card offers the watch-later button.</summary>
    public bool ShowWatchLaterButton
    {
        get => WatchLaterButton.Visibility == Visibility.Visible;
        set => WatchLaterButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public VideoCardItem? Item => _item;

    /// <summary>Completes once the cover being loaded has opened or failed; already complete when none is loading.</summary>
    public Task CoverSettled => _coverLoad?.Task ?? Task.CompletedTask;

    public void Bind(VideoCardItem item)
    {
        _item = item;
        _boundCoverUrl = null;
        _decodeWidth = 0;
        _coverBrush.ImageSource = null;
        SettleCover();

        PlayText.Text = FormatCount(item.PlayCount);
        DanmakuText.Text = FormatCount(item.DanmakuCount);
        DurationText.Text = FormatDuration(item.DurationSeconds);
        if (item.TitleSegments is { } segments && segments.Any(segment => segment.IsHighlighted))
        {
            HighlightedText.Apply(TitleText, segments);
        }
        else
        {
            TitleText.Text = item.Title;
        }

        var tag = item.IsFollowed ? "已关注" : item.RcmdReason;
        var hasTag = !string.IsNullOrEmpty(tag);
        var hasOwner = !string.IsNullOrEmpty(item.OwnerName);
        TagHost.Visibility = hasTag ? Visibility.Visible : Visibility.Collapsed;
        UpIcon.Visibility = hasTag || !hasOwner ? Visibility.Collapsed : Visibility.Visible;
        TagText.Text = tag ?? string.Empty;
        MetaText.Text = hasOwner ? $"{item.OwnerName}· {FormatPubDate(item.PubDate)}" : FormatPubDate(item.PubDate);

        var hasBadge = !string.IsNullOrEmpty(item.BadgeText);
        BadgeHost.Visibility = hasBadge ? Visibility.Visible : Visibility.Collapsed;
        BadgeText.Text = item.BadgeText ?? string.Empty;

        CountsRow.Visibility = item.ShowStats ? Visibility.Visible : Visibility.Collapsed;
        DanmakuStat.Visibility = item.ShowDanmakuCount ? Visibility.Visible : Visibility.Collapsed;
        CoverHost.Opacity = item.IsUnavailable ? UnavailableOpacity : 1;
        ProtectedCursor = InputSystemCursor.Create(item.IsUnavailable ? InputSystemCursorShape.Arrow : InputSystemCursorShape.Hand);

        ApplyWatchLater();
        ResetHover();
        InvalidateMeasure();
    }

    public void Unbind()
    {
        _item = null;
        _boundCoverUrl = null;
        _decodeWidth = 0;
        _coverBrush.ImageSource = null;
        SettleCover();
        ResetHover();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
        ApplyMetrics(VideoCardMetrics.For(XamlRoot?.Size.Width ?? 1707));

        var coverHeight = width * 9 / 16;
        if (CoverRow.Height.Value != coverHeight)
        {
            CoverRow.Height = new GridLength(coverHeight);
        }
        UpdateCover(width);
        return base.MeasureOverride(new Size(width, double.PositiveInfinity));
    }

    private void ApplyMetrics(VideoCardMetrics m)
    {
        if (ReferenceEquals(_metrics, m))
        {
            return;
        }
        _metrics = m;

        Info.Margin = new Thickness(0, m.InfoMarginTop, 0, 0);
        TitleText.FontSize = m.TitleFontSize;
        TitleText.LineHeight = m.TitleLineHeight;
        TitleText.Height = m.TitleBlockHeight;
        BottomRow.Height = m.SubLineHeight;
        MetaText.FontSize = m.SubFontSize;
        MetaText.LineHeight = m.SubLineHeight;
        PlayText.FontSize = DanmakuText.FontSize = DurationText.FontSize = m.SubFontSize;
        PlayText.LineHeight = DanmakuText.LineHeight = DurationText.LineHeight = m.IconSize;
        PlayIcon.Width = PlayIcon.Height = DanmakuIcon.Width = DanmakuIcon.Height = m.IconSize;
    }

    // Decode width is bucketed so window resizing does not re-decode the cover on every step.
    private void UpdateCover(double width)
    {
        if (_item?.CoverUrl is not { Length: > 0 } url || width <= 0)
        {
            return;
        }
        var scale = XamlRoot?.RasterizationScale ?? 1;
        var decodeWidth = (int)Math.Ceiling(width * scale / 64) * 64;
        if (url == _boundCoverUrl && decodeWidth <= _decodeWidth)
        {
            return;
        }
        if (url.StartsWith("//", StringComparison.Ordinal))
        {
            url = "https:" + url;
        }
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return;
        }
        _boundCoverUrl = _item.CoverUrl;
        _decodeWidth = decodeWidth;
        SettleCover();
        var load = _coverLoad = new TaskCompletionSource();
        var bitmap = new BitmapImage { DecodePixelWidth = decodeWidth, UriSource = uri };
        bitmap.ImageOpened += (_, _) => load.TrySetResult();
        bitmap.ImageFailed += (_, _) => load.TrySetResult();
        _coverBrush.ImageSource = bitmap;
    }

    /// <summary>Releases anyone waiting on the previous cover, which is no longer shown.</summary>
    private void SettleCover()
    {
        _coverLoad?.TrySetResult();
        _coverLoad = null;
    }

    /// <summary>Returns the card to its resting state without transitions.</summary>
    private void ResetHover()
    {
        _cardHovered = false;
        _coverHovered = false;
        _zoomTimer.Stop();
        _previewTimer.Stop();
        VideoCardPreview.LeaveHover(this);
        HidePreview();

        _coverVisual.StopAnimation("Scale");
        _coverVisual.Scale = Vector3.One;
        _statsVisual.StopAnimation("Opacity");
        _statsVisual.Opacity = 1;

        MoreButton.Opacity = 0;
        MoreButton.IsHitTestVisible = false;
        MoreBackground.Background = null;
        WatchLaterButton.Opacity = 0;
        WatchLaterButton.IsHitTestVisible = false;
        _titleHovered = false;
        _titleColor.Set(default);
        TitleText.ClearValue(TextBlock.ForegroundProperty);
        SetBottomRowHover(false);
    }

    /// <summary>Applies the hover for a pointer at <paramref name="position"/>, relative to the card.</summary>
    private void UpdateHover(Point position)
    {
        if (_item is null)
        {
            return;
        }
        SetCardHover(true);
        SetCoverHover(position.X >= 0 && position.Y >= 0
            && position.X < CoverHost.ActualWidth && position.Y < CoverHost.ActualHeight);
    }

    private void SetCardHover(bool hovered)
    {
        if (_cardHovered == hovered)
        {
            return;
        }
        _cardHovered = hovered;
        if (hovered)
        {
            var hasMenu = GetMenuItems().Count > 0;
            MoreButton.Opacity = hasMenu ? 1 : 0;
            MoreButton.IsHitTestVisible = hasMenu;
        }
        else if (!_menuOpen)
        {
            HideMoreButton();
        }
    }

    private void HideMoreButton()
    {
        MoreButton.Opacity = 0;
        MoreButton.IsHitTestVisible = false;
        MoreBackground.Background = null;
    }

    /// <summary>Starts the cover hover, or ends it: the preview stops at once, the cover and stats strip transition back.</summary>
    private void SetCoverHover(bool hovered)
    {
        if (_coverHovered == hovered)
        {
            return;
        }
        _coverHovered = hovered;
        if (hovered)
        {
            VideoCardPreview.EnterHover(this);
            WatchLaterButton.Opacity = 1;
            WatchLaterButton.IsHitTestVisible = true;
            AnimateOpacity(_statsVisual, 0, _linear, ZoomDelay);
            _zoomTimer.Start();
            _previewTimer.Start();
            return;
        }

        _zoomTimer.Stop();
        _previewTimer.Stop();
        VideoCardPreview.LeaveHover(this);
        HidePreview();

        AnimateZoom(1);
        AnimateOpacity(_statsVisual, 1, _linear, TimeSpan.Zero);
        WatchLaterButton.Opacity = 0;
        WatchLaterButton.IsHitTestVisible = false;
    }

    /// <summary>Ends both the cover and the card hover.</summary>
    internal void EndHover()
    {
        SetCoverHover(false);
        SetCardHover(false);
    }

    private void StartPreview()
    {
        if (!_coverHovered || _item is not { Cid: > 0 } item || XamlRoot is null)
        {
            return;
        }
        var scale = XamlRoot.RasterizationScale;
        var width = (int)Math.Round(CoverHost.ActualWidth * scale);
        var height = (int)Math.Round(CoverHost.ActualHeight * scale);
        if (width > 0 && height > 0)
        {
            VideoCardPreview.Start(this, item, width, height);
        }
    }

    /// <summary>Shows <paramref name="frame"/> over the cover, fading the preview layer in the first time.</summary>
    internal void ShowPreview(ImageSource frame)
    {
        if (!_coverHovered)
        {
            return;
        }
        _previewBrush.ImageSource = frame;
        if (PreviewImage.Visibility == Visibility.Visible)
        {
            return;
        }
        _previewVisual.Opacity = 0;
        _previewIconVisual.Opacity = 0;
        PreviewImage.Visibility = Visibility.Visible;
        PreviewIcon.Visibility = Visibility.Visible;
        AnimateOpacity(_previewVisual, 1, _ease, TimeSpan.Zero);
        AnimateOpacity(_previewIconVisual, PreviewIconOpacity, _ease, TimeSpan.Zero);
    }

    /// <summary>Removes the preview layer immediately, revealing the cover.</summary>
    internal void HidePreview()
    {
        _previewVisual.StopAnimation("Opacity");
        _previewIconVisual.StopAnimation("Opacity");
        PreviewImage.Visibility = Visibility.Collapsed;
        PreviewIcon.Visibility = Visibility.Collapsed;
        _previewBrush.ImageSource = null;
    }

    private void AnimateZoom(float scale)
    {
        var animation = _compositor.CreateVector3KeyFrameAnimation();
        animation.InsertKeyFrame(1, new Vector3(scale, scale, 1), _ease);
        animation.Duration = scale > 1 ? HoverTransition : HoverReturn;
        _coverVisual.StartAnimation("Scale", animation);
    }

    private void AnimateOpacity(Visual visual, float to, CompositionEasingFunction easing, TimeSpan delay)
    {
        var animation = _compositor.CreateScalarKeyFrameAnimation();
        animation.InsertKeyFrame(1, to, easing);
        animation.Duration = to > 0 ? HoverReturn : HoverTransition;
        animation.DelayTime = delay;
        visual.StartAnimation("Opacity", animation);
    }

    // Also re-arms the hover when the pointer is still over the card after a scroll or a window switch ended it.
    private void OnPointerMoved(object sender, PointerRoutedEventArgs e) => UpdateHover(e.GetCurrentPoint(Root).Position);

    // Exits bubble up from child elements while the pointer is still on the card, so only a position outside the card
    // ends the hover. Moving onto the open menu leaves the card even where the menu overlaps it.
    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        var position = e.GetCurrentPoint(Root).Position;
        var inside = position.X >= 0 && position.Y >= 0 && position.X < Root.ActualWidth && position.Y < Root.ActualHeight;
        if (inside && !_menuOpen)
        {
            UpdateHover(position);
        }
        else
        {
            EndHover();
        }
    }

    private void OnPointerCanceled(object sender, PointerRoutedEventArgs e) => EndHover();

    // Title hover: brand_pink with `color .2s linear`.
    private void OnTitlePointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (!ReferenceEquals(TitleText.Foreground, _titleColor.Brush))
        {
            _titleColor.Set(ThemeBrushes.GetColor(this, "Text1Brush"));
            TitleText.Foreground = _titleColor.Brush;
        }
        _titleHovered = true;
        _titleColor.To(ThemeBrushes.GetColor(this, "BrandPinkBrush"));
    }

    private void OnTitlePointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_titleHovered)
        {
            return;
        }
        _titleHovered = false;
        _titleColor.To(ThemeBrushes.GetColor(this, "Text1Brush"));
    }

    private void OnBottomRowPointerEntered(object sender, PointerRoutedEventArgs e) => SetBottomRowHover(HasOwnerLink);

    private void OnBottomRowPointerExited(object sender, PointerRoutedEventArgs e) => SetBottomRowHover(false);

    // Uploader row hover: icon and name turn brand_pink; clearing returns them to the text3 style colour.
    private void SetBottomRowHover(bool hovered)
    {
        if (hovered)
        {
            var pink = ThemeBrushes.Get(this, "BrandPinkBrush");
            UpIcon.Foreground = pink;
            MetaText.Foreground = pink;
        }
        else
        {
            UpIcon.ClearValue(ForegroundProperty);
            MetaText.ClearValue(TextBlock.ForegroundProperty);
        }
    }

    private bool HasOwnerLink => _item is { OwnerMid: > 0, OwnerName.Length: > 0 };

    private void OnBottomRowTapped(object sender, TappedRoutedEventArgs e)
    {
        if (HasOwnerLink)
        {
            e.Handled = true;
            Navigation.SpaceNavigation.Open(_item!.OwnerMid);
        }
    }

    private void OnMoreTapped(object sender, TappedRoutedEventArgs e) => e.Handled = true;

    private void ApplyWatchLater()
    {
        var added = _item is { } item && WatchLaterList.Contains(item.Aid);
        WatchLaterIcon.Glyph = added ? "VideoCardWatchLaterAdded" : "VideoCardWatchLater";
        BiliToolTip.SetText(WatchLaterButton, added ? "移除" : "稍后再看");
    }

    private async void OnWatchLaterClick(object sender, RoutedEventArgs e)
    {
        if (_item is not { } item)
        {
            return;
        }
        var message = await WatchLaterList.ToggleAsync(this, item.Aid);
        if (ReferenceEquals(_item, item))
        {
            ApplyWatchLater();
        }
        if (message is not null && XamlRoot is not null)
        {
            BiliToast.Show(this, message);
        }
    }

    private IReadOnlyList<BiliMenuItem> GetMenuItems()
    {
        if (_item is { } item && MenuItems is { } provider)
        {
            return provider(item);
        }
        return
        [
            new BiliMenuItem("内容不感兴趣", () => Dismiss(wholeOwner: false)),
            new BiliMenuItem("不想看此UP主", () => Dismiss(wholeOwner: true)),
        ];
    }

    private void Dismiss(bool wholeOwner)
    {
        if (_item is { } item)
        {
            Dismissed?.Invoke(item, wholeOwner);
        }
    }

    private void OnTapped(object sender, TappedRoutedEventArgs e)
    {
        if (_item is { IsUnavailable: false })
        {
            Invoked?.Invoke(_item);
        }
    }

    /// <summary>Counts of 10,000 or more are shown as 万, of 100,000,000 or more as 亿, truncated to one decimal.</summary>
    internal static string FormatCount(long value)
    {
        if (value >= 100_000_000)
        {
            return FormatUnit(value / 10_000_000, "亿");
        }
        if (value >= 10_000)
        {
            return FormatUnit(value / 1_000, "万");
        }
        return value.ToString(CultureInfo.InvariantCulture);
    }

    // `tenths` is the value in units of 0.1 of the target unit, already truncated.
    private static string FormatUnit(long tenths, string unit)
        => tenths % 10 == 0
            ? $"{tenths / 10}{unit}"
            : $"{tenths / 10}.{tenths % 10}{unit}";

    internal static string FormatDuration(int seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1
            ? $"{(int)t.TotalHours:D2}:{t.Minutes:D2}:{t.Seconds:D2}"
            : $"{t.Minutes:D2}:{t.Seconds:D2}";
    }

    internal static string FormatPubDate(DateTimeOffset date)
    {
        var now = DateTimeOffset.Now;
        var local = date.ToLocalTime();
        var age = now - local;
        if (age < TimeSpan.FromHours(1))
        {
            return $"{Math.Max(1, (int)age.TotalMinutes)}分钟前";
        }
        if (age < TimeSpan.FromHours(24))
        {
            return $"{(int)age.TotalHours}小时前";
        }
        if (local.Date == now.Date.AddDays(-1))
        {
            return "昨天";
        }
        return local.Year == now.Year
            ? $"{local.Month}-{local.Day}"
            : $"{local.Year}-{local.Month}-{local.Day}";
    }
}
