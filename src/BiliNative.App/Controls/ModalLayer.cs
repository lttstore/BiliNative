using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace BiliNative.App.Controls;

/// <summary>
/// Tells windows when a modal popup opens or closes on their content, so the title bar under the mask stops
/// dragging the window while the popup is shown.
/// </summary>
internal static class ModalLayer
{
    /// <summary>A modal popup opened (true) or closed (false) on the given XAML root.</summary>
    public static event Action<XamlRoot, bool>? Changed;

    public static void NotifyOpened(XamlRoot root) => Changed?.Invoke(root, true);

    public static void NotifyClosed(XamlRoot root) => Changed?.Invoke(root, false);

    /// <summary>
    /// Removes the window's drag areas and hands the whole client area to XAML, where the mask takes the input.
    /// </summary>
    public static void BlockDragRegions(AppWindow window)
    {
        var source = InputNonClientPointerSource.GetForWindowId(window.Id);
        var size = window.ClientSize;
        source.ClearRegionRects(NonClientRegionKind.Caption);
        source.SetRegionRects(NonClientRegionKind.Passthrough, [new RectInt32(0, 0, size.Width, size.Height)]);
    }
}
