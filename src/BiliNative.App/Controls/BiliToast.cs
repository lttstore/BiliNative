using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace BiliNative.App.Controls;

/// <summary>Bottom-centred transient message (base_toast): 36 high, 12 horizontal padding, 120 above the bottom edge.</summary>
public static class BiliToast
{
    private static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(2000);

    public static void Show(FrameworkElement anchor, string text)
    {
        var root = anchor.XamlRoot;
        if (root is null)
        {
            return;
        }

        var toast = new Border
        {
            Height = 36,
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(0, 0, 0, 120),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            CornerRadius = new CornerRadius(4),
            Background = (Brush)Application.Current.Resources["ToastBackgroundBrush"],
            Opacity = 0,
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(300) },
            Child = new TextBlock
            {
                Text = text,
                FontSize = 14,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            },
        };
        var layer = new Grid
        {
            Width = root.Size.Width,
            Height = root.Size.Height,
            IsHitTestVisible = false,
            Children = { toast },
        };
        var popup = new Popup { XamlRoot = root, Child = layer, IsOpen = true };
        toast.Opacity = 1;

        var timer = anchor.DispatcherQueue.CreateTimer();
        timer.Interval = Duration;
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            toast.Opacity = 0;
            var close = anchor.DispatcherQueue.CreateTimer();
            close.Interval = TimeSpan.FromMilliseconds(320);
            close.IsRepeating = false;
            close.Tick += (_, _) =>
            {
                close.Stop();
                popup.IsOpen = false;
            };
            close.Start();
        };
        timer.Start();
    }
}
