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
using Windows.UI;

namespace BiliNative.App.Controls;

/// <summary>Live room card (`bili-live-card`) or season card (`bili-bangumi-card`).</summary>
/// <remarks>
/// Hovering the cover zooms it to 1.05 after <see cref="ZoomDelay"/> and fades the stats strip out; the cover hit test
/// uses the cover's layout rectangle. Leaving the cover, recycling or scrolling ends the hover at once.
/// </remarks>
internal sealed partial class MediaCard : UserControl
{
    private const float HoverScale = 1.05f;
    private static readonly TimeSpan ZoomDelay = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan HoverTransition = TimeSpan.FromMilliseconds(200);

    private readonly ImageBrush _coverBrush = new() { Stretch = Stretch.UniformToFill };
    private readonly Compositor _compositor;
    private readonly Visual _coverVisual;
    private readonly Visual _statsVisual;
    private readonly CompositionEasingFunction _ease;
    private readonly DispatcherQueueTimer _zoomTimer;
    private readonly ColorTransition _titleColor = new(default);
    private MediaCardItem? _item;
    private string? _boundCoverUrl;
    private int _decodeWidth;
    private bool _coverHovered;
    private bool _titleHovered;

    public MediaCard()
    {
        InitializeComponent();
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Hand);
        CoverImage.Background = _coverBrush;

        _coverVisual = ElementCompositionPreview.GetElementVisual(CoverHost);
        _statsVisual = ElementCompositionPreview.GetElementVisual(StatsBar);
        _compositor = _coverVisual.Compositor;
        _ease = _compositor.CreateCubicBezierEasingFunction(new Vector2(0.25f, 0.1f), new Vector2(0.25f, 1f));
        CoverHost.SizeChanged += (_, e) => _coverVisual.CenterPoint = new Vector3((float)e.NewSize.Width / 2, (float)e.NewSize.Height / 2, 0);

        _zoomTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _zoomTimer.Interval = ZoomDelay;
        _zoomTimer.IsRepeating = false;
        _zoomTimer.Tick += (_, _) => AnimateZoom(HoverScale);

        _titleColor.Completed += (_, _) =>
        {
            if (!_titleHovered)
            {
                TitleText.ClearValue(TextBlock.ForegroundProperty);
            }
        };

        var moved = new PointerEventHandler(OnPointerMoved);
        Root.AddHandler(PointerEnteredEvent, moved, true);
        Root.AddHandler(PointerMovedEvent, moved, true);
        Root.AddHandler(PointerExitedEvent, new PointerEventHandler(OnPointerExited), true);
        Root.AddHandler(PointerCanceledEvent, new PointerEventHandler(OnPointerCanceled), true);

        EffectiveViewportChanged += (_, _) => SetCoverHover(false);
        Unloaded += (_, _) => ResetHover();
    }

    /// <summary>Raised when the card is clicked.</summary>
    public event Action<MediaCardItem>? Invoked;

    /// <summary>Height of a card of <paramref name="shape"/> that is <paramref name="width"/> wide.</summary>
    internal static double MeasureHeight(MediaCardShape shape, double width)
        => CoverHeight(shape, width) + InfoMarginTop(shape) + 22 + 4 + 16;

    internal static double CoverHeight(MediaCardShape shape, double width)
        => shape == MediaCardShape.Vertical ? width * 4 / 3 : width * 9 / 16;

    internal static double InfoMarginTop(MediaCardShape shape) => shape == MediaCardShape.Live ? 10 : 8;

    public void Bind(MediaCardItem item)
    {
        _item = item;
        _boundCoverUrl = null;
        _decodeWidth = 0;
        _coverBrush.ImageSource = null;

        var live = item.Shape == MediaCardShape.Live;
        Info.Margin = new Thickness(0, InfoMarginTop(item.Shape), 0, 0);
        TitleText.FontSize = live ? 15 : 14;
        SubtitleText.FontSize = live ? 13 : 12;
        if (item.TitleSegments is { } segments && segments.Any(segment => segment.IsHighlighted))
        {
            HighlightedText.Apply(TitleText, segments);
        }
        else
        {
            TitleText.Text = item.Title;
        }
        SubtitleText.Text = item.Subtitle;

        // Live strip: 38 high, 0 8 6 padding, fading to .8; season strip: 8 padding, fading to .5.
        StatsBar.Padding = live ? new Thickness(8, 0, 8, 6) : new Thickness(8, 0, 8, 8);
        StatsGradientEnd.Color = live ? Color.FromArgb(0xCC, 0, 0, 0) : Color.FromArgb(0x80, 0, 0, 0);
        StatsLeftHost.Visibility = string.IsNullOrEmpty(item.StatsLeft) ? Visibility.Collapsed : Visibility.Visible;
        StatsLeftText.Text = item.StatsLeft ?? string.Empty;
        StatsRightText.Text = item.StatsRight ?? string.Empty;
        StatsRightText.Foreground = new SolidColorBrush(ParseColor(item.StatsRightColor) ?? Microsoft.UI.Colors.White);
        StatsBar.Visibility = string.IsNullOrEmpty(item.StatsLeft) && string.IsNullOrEmpty(item.StatsRight)
            ? Visibility.Collapsed
            : Visibility.Visible;

        BindBadge(item);
        RankHost.Visibility = item.Rank > 0 ? Visibility.Visible : Visibility.Collapsed;
        RankHost.Rank = item.Rank;

        ResetHover();
        InvalidateMeasure();
    }

    public void Unbind()
    {
        _item = null;
        _boundCoverUrl = null;
        _decodeWidth = 0;
        _coverBrush.ImageSource = null;
        BadgeImage.Source = null;
        ResetHover();
    }

    private void BindBadge(MediaCardItem item)
    {
        if (ToUri(item.BadgeImageUrl) is { } badgeUri)
        {
            BadgeImage.Source = new BitmapImage { UriSource = badgeUri, DecodePixelHeight = 66 };
            BadgeImage.Visibility = Visibility.Visible;
            BadgeHost.Visibility = Visibility.Collapsed;
            return;
        }
        BadgeImage.Source = null;
        BadgeImage.Visibility = Visibility.Collapsed;
        var hasText = !string.IsNullOrEmpty(item.BadgeText);
        BadgeHost.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
        BadgeText.Text = item.BadgeText ?? string.Empty;
        BadgeHost.Background = new SolidColorBrush(ParseColor(item.BadgeColor) ?? ThemeBrushes.GetColor(this, "BrandPinkBrush"));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
        var shape = _item?.Shape ?? MediaCardShape.Horizontal;
        var coverHeight = CoverHeight(shape, width);
        if (CoverRow.Height.Value != coverHeight)
        {
            CoverRow.Height = new GridLength(coverHeight);
        }
        UpdateCover(width);
        base.MeasureOverride(new Size(width, double.PositiveInfinity));
        return new Size(width, MeasureHeight(shape, width));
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
        if (ToUri(url) is not { } uri)
        {
            return;
        }
        _boundCoverUrl = url;
        _decodeWidth = decodeWidth;
        _coverBrush.ImageSource = new BitmapImage { DecodePixelWidth = decodeWidth, UriSource = uri };
    }

    private void ResetHover()
    {
        _coverHovered = false;
        _zoomTimer.Stop();
        _coverVisual.StopAnimation("Scale");
        _coverVisual.Scale = Vector3.One;
        _statsVisual.StopAnimation("Opacity");
        _statsVisual.Opacity = 1;
        _titleHovered = false;
        _titleColor.Set(default);
        TitleText.ClearValue(TextBlock.ForegroundProperty);
    }

    private void SetCoverHover(bool hovered)
    {
        if (_coverHovered == hovered || (hovered && _item is null))
        {
            return;
        }
        _coverHovered = hovered;
        if (hovered)
        {
            AnimateOpacity(_statsVisual, 0, HoverTransition);
            _zoomTimer.Start();
        }
        else
        {
            _zoomTimer.Stop();
            AnimateZoom(1);
            AnimateOpacity(_statsVisual, 1, TimeSpan.Zero);
        }
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var p = e.GetCurrentPoint(Root).Position;
        SetCoverHover(p.X >= 0 && p.Y >= 0 && p.X < CoverHost.ActualWidth && p.Y < CoverHost.ActualHeight);
    }

    // Exits bubble up from child elements while the pointer is still on the card, so the position decides.
    private void OnPointerExited(object sender, PointerRoutedEventArgs e) => OnPointerMoved(sender, e);

    private void OnPointerCanceled(object sender, PointerRoutedEventArgs e) => SetCoverHover(false);

    private void AnimateZoom(float scale)
    {
        var animation = _compositor.CreateVector3KeyFrameAnimation();
        animation.InsertKeyFrame(1, new Vector3(scale, scale, 1), _ease);
        animation.Duration = HoverTransition;
        _coverVisual.StartAnimation("Scale", animation);
    }

    private void AnimateOpacity(Visual visual, float to, TimeSpan delay)
    {
        var animation = _compositor.CreateScalarKeyFrameAnimation();
        animation.InsertKeyFrame(1, to, _compositor.CreateLinearEasingFunction());
        animation.Duration = HoverTransition;
        animation.DelayTime = delay;
        visual.StartAnimation("Opacity", animation);
    }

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

    private void OnTapped(object sender, TappedRoutedEventArgs e)
    {
        if (_item is { } item)
        {
            Invoked?.Invoke(item);
        }
    }

    private static Uri? ToUri(string? url)
    {
        if (string.IsNullOrEmpty(url))
        {
            return null;
        }
        if (url.StartsWith("//", StringComparison.Ordinal))
        {
            url = "https:" + url;
        }
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri : null;
    }

    /// <summary>Parses #RRGGBB or #AARRGGBB.</summary>
    internal static Color? ParseColor(string? hex)
    {
        if (string.IsNullOrEmpty(hex) || hex[0] != '#'
            || !uint.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
        {
            return null;
        }
        return hex.Length switch
        {
            7 => Color.FromArgb(0xFF, (byte)(value >> 16), (byte)(value >> 8), (byte)value),
            9 => Color.FromArgb((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value),
            _ => null,
        };
    }
}
