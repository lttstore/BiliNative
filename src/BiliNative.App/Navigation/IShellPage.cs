using Microsoft.UI.Xaml;

namespace BiliNative.App.Navigation;

/// <summary>
/// Implemented by pages that place content into the header tab slot (header_slot), e.g. the home tabs.
/// </summary>
public interface IShellPage
{
    /// <summary>Content shown in the header slot at x=200, or null for an empty slot.</summary>
    FrameworkElement? HeaderContent { get; }

    /// <summary>Elements inside <see cref="HeaderContent"/> that must stay clickable (excluded from window dragging).</summary>
    IEnumerable<FrameworkElement> HeaderInteractiveElements { get; }
}
