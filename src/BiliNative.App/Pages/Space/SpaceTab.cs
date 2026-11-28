using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BiliNative.App.Pages.Space;

/// <summary>What a tab's content view gets from the space page.</summary>
/// <param name="Mid">The user whose space is shown.</param>
/// <param name="Scroller">
/// The page's scroll container. The content view is laid out inside it at full height (it must not scroll on its
/// own) and can watch it to load further pages.
/// </param>
/// <param name="ScrollToContentTop">
/// Scrolls the page up to where the tab row starts to stick, so the top of the tab content shows under it; a page
/// scrolled less far stays where it is. For content that starts over, e.g. after its sort order changed.
/// </param>
internal sealed record SpaceTabContext(long Mid, ScrollViewer Scroller, Action ScrollToContentTop);

/// <summary>
/// A tab of the space page: its label and the factory of its content view. The view is created the first time the
/// tab is selected and kept while the page lives; it fills the area under the tab row, inside the page's 40px side
/// padding.
/// </summary>
internal sealed record SpaceTab(string Title, Func<SpaceTabContext, FrameworkElement> CreateContent);
