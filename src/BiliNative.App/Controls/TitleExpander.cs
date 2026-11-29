using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace BiliNative.App.Controls;

/// <summary>
/// Shows the whole of a trimmed title while it is hovered: <c>controls:TitleExpander.IsEnabled="True"</c>.
/// The full text is drawn in a popup laid exactly over the title, on the background behind it, and unfolds downwards
/// over whatever sits below; the page layout never changes. The popup ignores input, so the title underneath keeps
/// its hover, clicks and cursor. Titles that fit are left alone.
/// </summary>
public static class TitleExpander
{
    private static readonly TimeSpan HoverDelay = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan ExpandDuration = TimeSpan.FromMilliseconds(220);
    private static readonly TimeSpan CollapseDuration = TimeSpan.FromMilliseconds(140);

    /// <summary>Extra background below the last line, so the text does not end flush against what it covers.</summary>
    private const double BottomPadding = 6;

    private const double EdgeMargin = 4;

    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(TitleExpander), new PropertyMetadata(false, OnIsEnabledChanged));

    private static readonly DependencyProperty IsHookedProperty = DependencyProperty.RegisterAttached(
        "IsHooked", typeof(bool), typeof(TitleExpander), new PropertyMetadata(false));

    private static DispatcherQueueTimer? s_timer;
    private static TextBlock? s_pending;
    private static Expansion? s_open;

    public static bool GetIsEnabled(TextBlock element) => (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(TextBlock element, bool value) => element.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock block)
        {
            return;
        }

        if (e.NewValue is not true)
        {
            Dismiss(block, animate: false);
            return;
        }

        if ((bool)block.GetValue(IsHookedProperty))
        {
            return;
        }

        block.SetValue(IsHookedProperty, true);
        block.AddHandler(UIElement.PointerEnteredEvent, new PointerEventHandler(OnPointerEntered), true);
        block.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler(OnPointerLeft), true);
        block.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(OnPointerLeft), true);
        block.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(OnPointerLeft), true);
        block.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnPointerPressed), true);
        block.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(OnPointerPressed), true);
        // Scrolling or a relayout moves the title away from the popup laid over it.
        block.EffectiveViewportChanged += (sender, _) => Dismiss(sender, animate: false);
        block.SizeChanged += (sender, _) => Dismiss((TextBlock)sender, animate: false);
        block.Unloaded += (sender, _) => Dismiss((TextBlock)sender, animate: false);
    }

    private static void OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        var block = (TextBlock)sender;
        if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch || !GetIsEnabled(block))
        {
            return;
        }

        if (s_open?.Owner == block || s_pending == block)
        {
            return;
        }

        s_pending = block;
        var timer = s_timer ??= CreateTimer(block.DispatcherQueue);
        timer.Stop();
        timer.Interval = HoverDelay;
        timer.Start();
    }

    private static void OnPointerLeft(object sender, PointerRoutedEventArgs e) => Dismiss((TextBlock)sender, animate: true);

    // A press starts navigation or a drag; the title should not stay unfolded over what comes next.
    private static void OnPointerPressed(object sender, PointerRoutedEventArgs e) => Dismiss((TextBlock)sender, animate: false);

    private static void Dismiss(FrameworkElement element, bool animate)
    {
        if (s_pending == element)
        {
            s_timer?.Stop();
            s_pending = null;
        }

        if (s_open is { } open && open.Owner == element)
        {
            s_open = null;
            open.Close(animate);
        }
    }

    private static DispatcherQueueTimer CreateTimer(DispatcherQueue queue)
    {
        var timer = queue.CreateTimer();
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            var block = s_pending;
            s_pending = null;
            if (block is not null)
            {
                s_open?.Close(animate: false);
                s_open = Expansion.TryOpen(block);
            }
        };
        return timer;
    }

    private sealed class Expansion
    {
        private readonly Popup _popup;
        private readonly TextBlock _copy;
        private readonly Visual _visual;
        private readonly InsetClip _clip;
        private readonly long _foregroundToken;
        private readonly float _hiddenInset;

        private Expansion(TextBlock owner, Popup popup, TextBlock copy, Visual visual, InsetClip clip, float hiddenInset)
        {
            Owner = owner;
            _popup = popup;
            _copy = copy;
            _visual = visual;
            _clip = clip;
            _hiddenInset = hiddenInset;
            // Hover colours are applied to the title while it is unfolded; the copy shows them too.
            _foregroundToken = owner.RegisterPropertyChangedCallback(
                TextBlock.ForegroundProperty, (_, _) => _copy.Foreground = Owner.Foreground);
        }

        public TextBlock Owner { get; }

        public static Expansion? TryOpen(TextBlock owner)
        {
            if (!owner.IsLoaded || owner.XamlRoot is not { } root || !owner.IsTextTrimmed
                || owner.ActualWidth - owner.Padding.Right <= 0 || owner.ActualHeight <= 0)
            {
                return null;
            }

            // Right padding keeps the title clear of a button beside it; the popup leaves that strip uncovered.
            var width = owner.ActualWidth - owner.Padding.Right;
            var copy = CopyOf(owner);
            copy.Measure(new Size(width, double.PositiveInfinity));
            var origin = owner.TransformToVisual(null).TransformPoint(new Point(0, 0));
            var available = root.Size.Height - origin.Y - EdgeMargin;
            var fullHeight = Math.Min(copy.DesiredSize.Height + BottomPadding, available);
            if (fullHeight <= owner.ActualHeight + 0.5)
            {
                return null;
            }

            var host = new Border
            {
                Width = width,
                Height = fullHeight,
                Background = BackgroundBehind(owner),
                CornerRadius = new CornerRadius(0, 0, 4, 4),
                IsHitTestVisible = false,
                RequestedTheme = owner.ActualTheme,
                Child = copy,
            };

            var popup = new Popup
            {
                XamlRoot = root,
                Child = host,
                IsHitTestVisible = false,
                ShouldConstrainToRootBounds = true,
                HorizontalOffset = origin.X,
                VerticalOffset = origin.Y,
            };

            // The clip starts at the title's own height, so the first frame matches the title exactly.
            var visual = ElementCompositionPreview.GetElementVisual(host);
            var hiddenInset = (float)(fullHeight - owner.ActualHeight);
            var clip = visual.Compositor.CreateInsetClip(0, 0, 0, hiddenInset);
            visual.Clip = clip;
            popup.IsOpen = true;

            var expansion = new Expansion(owner, popup, copy, visual, clip, hiddenInset);
            expansion.AnimateInset(0, ExpandDuration, onDone: null);
            return expansion;
        }

        public void Close(bool animate)
        {
            Owner.UnregisterPropertyChangedCallback(TextBlock.ForegroundProperty, _foregroundToken);
            if (!animate)
            {
                Remove();
                return;
            }

            AnimateInset(_hiddenInset, CollapseDuration, Remove);
        }

        private void Remove()
        {
            _popup.IsOpen = false;
            _popup.Child = null;
        }

        private void AnimateInset(float to, TimeSpan duration, Action? onDone)
        {
            var compositor = _visual.Compositor;
            var animation = compositor.CreateScalarKeyFrameAnimation();
            // cubic-bezier(.2, 0, 0, 1): quick start, long settle.
            var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0), new Vector2(0, 1));
            animation.InsertKeyFrame(1, to, easing);
            animation.Duration = duration;

            var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            _clip.StartAnimation(nameof(InsetClip.BottomInset), animation);
            batch.End();
            if (onDone is not null)
            {
                batch.Completed += (_, _) => onDone();
            }
        }

        /// <summary>The title's text and typography, wrapped without a line limit at the title's width.</summary>
        private static TextBlock CopyOf(TextBlock owner)
        {
            var copy = new TextBlock
            {
                FontFamily = owner.FontFamily,
                FontSize = owner.FontSize,
                FontWeight = owner.FontWeight,
                FontStyle = owner.FontStyle,
                CharacterSpacing = owner.CharacterSpacing,
                LineHeight = owner.LineHeight,
                LineStackingStrategy = owner.LineStackingStrategy,
                TextAlignment = owner.TextAlignment,
                Padding = new Thickness(owner.Padding.Left, owner.Padding.Top, 0, owner.Padding.Bottom),
                Foreground = owner.Foreground,
                TextWrapping = TextWrapping.Wrap,
                IsHitTestVisible = false,
            };

            if (owner.Inlines.Count > 0 && owner.Inlines.All(inline => inline is Run))
            {
                foreach (Run run in owner.Inlines)
                {
                    var clone = new Run { Text = run.Text };
                    if (run.ReadLocalValue(TextElement.ForegroundProperty) != DependencyProperty.UnsetValue)
                    {
                        clone.Foreground = run.Foreground;
                    }

                    if (run.ReadLocalValue(TextElement.FontWeightProperty) != DependencyProperty.UnsetValue)
                    {
                        clone.FontWeight = run.FontWeight;
                    }

                    copy.Inlines.Add(clone);
                }
            }
            else
            {
                copy.Text = owner.Text;
            }

            return copy;
        }

        /// <summary>
        /// The nearest opaque background behind the title (the card or the page), so the unfolded text reads as part
        /// of the title rather than a floating tooltip.
        /// </summary>
        private static Brush BackgroundBehind(TextBlock owner)
        {
            for (var element = VisualTreeHelper.GetParent(owner); element is not null; element = VisualTreeHelper.GetParent(element))
            {
                var brush = element switch
                {
                    Panel panel => panel.Background,
                    Border border => border.Background,
                    Control control => control.Background,
                    ContentPresenter presenter => presenter.Background,
                    _ => null,
                };
                if (brush is SolidColorBrush { Color.A: 255, Opacity: >= 1 } solid)
                {
                    return solid;
                }
            }

            return ThemeBrushes.Get(owner, "Bg1Brush");
        }
    }
}
