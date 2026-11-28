using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace BiliNative.App.Player.Controls;

/// <summary>
/// Keeps a list where the user left it while another page covers it. From <see cref="Hold"/> on, any change of the
/// vertical offset that the user did not make is put back, until the user scrolls or presses the list again or
/// <see cref="Release"/> is called.
/// </summary>
internal sealed class ScrollOffsetLock
{
    private readonly ScrollViewer _scroller;
    private double? _offset;

    /// <param name="content">The scrolled element; its size decides how far the list can scroll.</param>
    public ScrollOffsetLock(ScrollViewer scroller, FrameworkElement content)
    {
        _scroller = scroller;
        scroller.ViewChanged += (_, _) => Restore();
        // An offset beyond a shortened list cannot be restored until the list has its length back.
        content.SizeChanged += (_, _) => Restore();
        scroller.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, _) => Release()), true);
        scroller.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => Release()), true);
    }

    /// <summary>Remembers the current offset; a hold already in place keeps its own.</summary>
    public void Hold() => _offset ??= _scroller.VerticalOffset;

    public void Release() => _offset = null;

    /// <summary>Scrolls back to the held offset, without animation, when the list is elsewhere.</summary>
    public void Restore()
    {
        if (_offset is { } offset && Math.Abs(_scroller.VerticalOffset - offset) > 0.5)
        {
            _scroller.ChangeView(null, offset, null, true);
        }
    }
}
