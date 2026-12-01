using System.Numerics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;

namespace BiliNative.App.Controls;

/// <summary>
/// Hover tooltip drawn in a popup inside the window: <c>controls:BiliToolTip.Text="…"</c>.
/// Replaces ToolTipService, whose tooltips open in a separate popup window; showing that window resets the pointer
/// to the arrow over hand-cursor buttons until it finishes opening.
/// Like the system tooltip it opens above the pointer after a short hover and closes on leave, press or wheel.
/// </summary>
public static class BiliToolTip
{
    private static readonly TimeSpan InitialDelay = TimeSpan.FromMilliseconds(400);
    // Moving straight from one tooltip owner to the next opens the next tooltip without the hover delay.
    private static readonly TimeSpan BetweenShowWindow = TimeSpan.FromMilliseconds(500);
    // A leave closes the tooltip only when the pointer does not come back within this time: WinUI can report a
    // leave right followed by an enter while the pointer rests on the owner, which would make the tooltip blink.
    private static readonly TimeSpan LeaveDelay = TimeSpan.FromMilliseconds(100);
    private const double PointerGapAbove = 12;
    private const double PointerGapBelow = 24;
    private const double EdgeMargin = 4;

    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(BiliToolTip), new PropertyMetadata(null, OnTextChanged));

    private static readonly DependencyProperty IsHookedProperty = DependencyProperty.RegisterAttached(
        "IsHooked", typeof(bool), typeof(BiliToolTip), new PropertyMetadata(false));

    private static DispatcherQueueTimer? s_timer;
    private static DispatcherQueueTimer? s_leaveTimer;
    private static FrameworkElement? s_leaving;
    private static FrameworkElement? s_pending;
    private static Point s_pointer;
    private static FrameworkElement? s_owner;
    private static Popup? s_popup;
    private static TextBlock? s_textBlock;
    private static DateTime s_closedAt = DateTime.MinValue;

    public static string? GetText(FrameworkElement element) => (string?)element.GetValue(TextProperty);

    public static void SetText(FrameworkElement element, string? value) => element.SetValue(TextProperty, value);

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element)
        {
            return;
        }
        var text = e.NewValue as string;
        AutomationProperties.SetHelpText(element, text ?? string.Empty);
        if (!(bool)element.GetValue(IsHookedProperty))
        {
            element.SetValue(IsHookedProperty, true);
            element.AddHandler(UIElement.PointerEnteredEvent, new PointerEventHandler(OnPointerEntered), true);
            element.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnPointerMoved), true);
            element.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler(OnPointerLeft), true);
            element.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(OnPointerLeft), true);
            element.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(OnPointerLeft), true);
            element.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnPointerPressed), true);
            element.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(OnPointerPressed), true);
            element.Unloaded += (_, _) => Dismiss(element);
        }

        if (s_owner == element && s_textBlock is not null)
        {
            if (string.IsNullOrEmpty(text))
            {
                Close();
            }
            else
            {
                s_textBlock.Text = text;
            }
        }
    }

    private static void OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        var element = (FrameworkElement)sender;
        if (s_leaving == element)
        {
            s_leaveTimer?.Stop();
            s_leaving = null;
        }
        if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch || string.IsNullOrEmpty(GetText(element)))
        {
            return;
        }
        if (s_owner == element || s_pending == element)
        {
            return;
        }
        Close();
        s_pending = element;
        s_pointer = e.GetCurrentPoint(null).Position;

        var timer = s_timer ??= CreateTimer(element.DispatcherQueue);
        timer.Stop();
        timer.Interval = DateTime.UtcNow - s_closedAt < BetweenShowWindow ? TimeSpan.FromMilliseconds(1) : InitialDelay;
        timer.Start();
    }

    private static void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        // The tooltip opens where the pointer rests, then stays put.
        if (ReferenceEquals(s_pending, sender))
        {
            s_pointer = e.GetCurrentPoint(null).Position;
        }
    }

    private static void OnPointerLeft(object sender, PointerRoutedEventArgs e)
    {
        var element = (FrameworkElement)sender;
        if (s_owner != element && s_pending != element)
        {
            return;
        }
        s_leaving = element;
        var timer = s_leaveTimer ??= CreateLeaveTimer(element.DispatcherQueue);
        timer.Stop();
        timer.Start();
    }

    private static void OnPointerPressed(object sender, PointerRoutedEventArgs e) => Dismiss((FrameworkElement)sender);

    private static void Dismiss(FrameworkElement element)
    {
        if (s_pending == element)
        {
            s_timer?.Stop();
            s_pending = null;
        }
        if (s_owner == element)
        {
            Close();
        }
    }

    private static DispatcherQueueTimer CreateLeaveTimer(DispatcherQueue queue)
    {
        var timer = queue.CreateTimer();
        timer.IsRepeating = false;
        timer.Interval = LeaveDelay;
        timer.Tick += (_, _) =>
        {
            var element = s_leaving;
            s_leaving = null;
            if (element is not null)
            {
                Dismiss(element);
            }
        };
        return timer;
    }

    private static DispatcherQueueTimer CreateTimer(DispatcherQueue queue)
    {
        var timer = queue.CreateTimer();
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            var element = s_pending;
            s_pending = null;
            if (element is not null)
            {
                Open(element);
            }
        };
        return timer;
    }

    private static void Open(FrameworkElement owner)
    {
        var text = GetText(owner);
        if (string.IsNullOrEmpty(text) || owner.XamlRoot is null || !owner.IsLoaded)
        {
            return;
        }

        s_textBlock = new TextBlock { Text = text, Style = (Style)Application.Current.Resources["BiliToolTipTextStyle"] };
        var bubble = new Border
        {
            Style = (Style)Application.Current.Resources["BiliToolTipBorderStyle"],
            Child = s_textBlock,
            Shadow = new ThemeShadow(),
            Translation = new Vector3(0, 0, 16),
        };
        // The theme host carries the owner's theme so the bubble's theme resources resolve like the owner's.
        var host = new Grid { RequestedTheme = owner.ActualTheme, IsHitTestVisible = false, Children = { bubble } };
        host.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = host.DesiredSize;

        var root = owner.XamlRoot.Size;
        var x = Math.Clamp(s_pointer.X - size.Width / 2, EdgeMargin, Math.Max(EdgeMargin, root.Width - size.Width - EdgeMargin));
        var y = s_pointer.Y - PointerGapAbove - size.Height;
        if (y < EdgeMargin)
        {
            y = Math.Min(s_pointer.Y + PointerGapBelow, Math.Max(EdgeMargin, root.Height - size.Height - EdgeMargin));
        }

        s_owner = owner;
        s_popup = new Popup
        {
            XamlRoot = owner.XamlRoot,
            Child = host,
            IsHitTestVisible = false,
            ShouldConstrainToRootBounds = true,
            HorizontalOffset = x,
            VerticalOffset = y,
        };
        s_popup.IsOpen = true;

        var fadeIn = new FadeInThemeAnimation();
        Storyboard.SetTarget(fadeIn, bubble);
        new Storyboard { Children = { fadeIn } }.Begin();
    }

    private static void Close()
    {
        if (s_popup is { } popup)
        {
            popup.IsOpen = false;
            popup.Child = null;
            s_closedAt = DateTime.UtcNow;
        }
        s_popup = null;
        s_owner = null;
        s_textBlock = null;
    }
}
