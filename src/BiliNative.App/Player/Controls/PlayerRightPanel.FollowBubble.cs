using System.Numerics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.Foundation;

namespace BiliNative.App.Player.Controls;

/// <summary>
/// The outcome of following the uploader, shown in a bubble under the follow button while the button is in view.
/// </summary>
public sealed partial class PlayerRightPanel
{
    private static readonly TimeSpan FollowBubbleDuration = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan FollowBubbleFailureDuration = TimeSpan.FromSeconds(3);

    /// <summary>Space between the button and the bubble, which the arrow bridges.</summary>
    private const double FollowBubbleGap = 8;

    /// <summary>Distance the bubble keeps from the panel's left edge, and from its right edge before the scroll bar.</summary>
    private const double FollowBubbleInsetLeft = 8;
    private const double FollowBubbleInsetRight = 12;

    /// <summary>Distance the arrow (8 wide) keeps from the ends of the pill.</summary>
    private const double FollowBubbleArrowInset = 12;
    private const double FollowBubbleArrowSize = 8;

    /// <summary>Slide distance of the bubble as it fades in and out.</summary>
    private const float FollowBubbleSlide = 4;

    private DispatcherQueueTimer? _followBubbleTimer;

    private void InitializeFollowBubble()
    {
        _followBubbleTimer = DispatcherQueue.CreateTimer();
        _followBubbleTimer.IsRepeating = false;
        _followBubbleTimer.Tick += (_, _) => HideFollowBubble();

        // Shadow 0 2px 6px rgba(0,0,0,.2), shaped like the pill.
        var compositor = ElementCompositionPreview.GetElementVisual(FollowBubbleShadow).Compositor;
        var shadow = compositor.CreateDropShadow();
        shadow.BlurRadius = 6;
        shadow.Opacity = 0.2f;
        shadow.Color = Microsoft.UI.Colors.Black;
        shadow.Offset = new Vector3(0, 2, 0);
        shadow.Mask = FollowBubbleShape.GetAlphaMask();
        var sprite = compositor.CreateSpriteVisual();
        sprite.Shadow = shadow;
        ElementCompositionPreview.SetElementChildVisual(FollowBubbleShadow, sprite);
        FollowBubbleShadow.SizeChanged += (_, e) => sprite.Size = new Vector2((float)e.NewSize.Width, (float)e.NewSize.Height);
    }

    private void OnFollowFeedback(FollowFeedback feedback)
    {
        if (IsFollowButtonInView())
        {
            ShowFollowBubble(feedback.Text, feedback.IsFailure);
            feedback.IsShown = true;
        }
    }

    /// <summary>The panel is shown on the 简介 tab with the whole follow button scrolled into view.</summary>
    private bool IsFollowButtonInView()
    {
        if (!IsLoaded || Visibility != Visibility.Visible || Opacity <= 0
            || IntroScroller.Visibility != Visibility.Visible || FollowButton.ActualHeight <= 0)
        {
            return false;
        }
        var button = FollowButton.TransformToVisual(IntroScroller)
            .TransformBounds(new Rect(0, 0, FollowButton.ActualWidth, FollowButton.ActualHeight));
        return button.Top >= 0 && button.Bottom <= IntroScroller.ViewportHeight;
    }

    private void ShowFollowBubble(string text, bool isFailure)
    {
        FollowBubbleText.Text = text;
        FollowBubbleDoneIcon.Visibility = isFailure ? Visibility.Collapsed : Visibility.Visible;
        FollowBubbleErrorIcon.Visibility = isFailure ? Visibility.Visible : Visibility.Collapsed;
        FollowBubble.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = FollowBubble.DesiredSize;

        // Centred under the button, moved sideways as far as needed to stay inside the panel.
        var button = FollowButton.TransformToVisual(FollowBubbleLayer)
            .TransformBounds(new Rect(0, 0, FollowButton.ActualWidth, FollowButton.ActualHeight));
        var panel = TransformToVisual(FollowBubbleLayer).TransformBounds(new Rect(0, 0, ActualWidth, ActualHeight));
        var centre = button.X + button.Width / 2;
        var minLeft = panel.Left + FollowBubbleInsetLeft;
        var maxLeft = Math.Max(minLeft, panel.Right - FollowBubbleInsetRight - size.Width);
        var left = Math.Clamp(centre - size.Width / 2, minLeft, maxLeft);
        Microsoft.UI.Xaml.Controls.Canvas.SetLeft(FollowBubble, left);
        Microsoft.UI.Xaml.Controls.Canvas.SetTop(FollowBubble, button.Bottom + FollowBubbleGap);
        var arrow = Math.Clamp(
            centre - left - FollowBubbleArrowSize / 2,
            FollowBubbleArrowInset,
            Math.Max(FollowBubbleArrowInset, size.Width - FollowBubbleArrowInset - FollowBubbleArrowSize));
        FollowBubbleArrow.Margin = new Thickness(arrow, -FollowBubbleArrowSize / 2, 0, 0);

        FollowBubble.Opacity = 1;
        FollowBubble.Translation = Vector3.Zero;
        _followBubbleTimer!.Stop();
        _followBubbleTimer.Interval = isFailure ? FollowBubbleFailureDuration : FollowBubbleDuration;
        _followBubbleTimer.Start();
    }

    private void HideFollowBubble()
    {
        _followBubbleTimer?.Stop();
        FollowBubble.Opacity = 0;
        FollowBubble.Translation = new Vector3(0, -FollowBubbleSlide, 0);
    }
}
