using BiliNative.App.Controls;
using BiliNative.App.Controls.Dynamic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BiliNative.App.Pages.Space;

/// <summary>
/// The 动态 tab of the space page: the user's dynamics as the 595 wide card column of the dynamic page, on a bg2
/// panel that sets the cards off from the page.
/// </summary>
internal sealed class SpaceDynamicTab : UserControl
{
    private const double ColumnWidth = 595;

    private readonly Border _panel;

    public SpaceDynamicTab(SpaceTabContext context)
    {
        var feed = new DynamicFeedView
        {
            Width = ColumnWidth,
            HorizontalAlignment = HorizontalAlignment.Center,
            EmptyText = "TA还没有发布动态",
            LogName = "space-dynamic",
        };
        _panel = new Border
        {
            Margin = new Thickness(0, 20, 0, 40),
            Padding = new Thickness(0, 10, 0, 0),
            CornerRadius = new CornerRadius(6),
            Child = feed,
        };
        Content = _panel;
        IsTabStop = false;

        ThemeBrushes.Track(this, () => ApplyTheme());
        Loaded += (_, _) => ApplyTheme();
        feed.Load((offset, cancellationToken) => App.Bili.Dynamic.GetSpaceFeedAsync(context.Mid, offset, cancellationToken));
    }

    private void ApplyTheme() => _panel.Background = ThemeBrushes.Get(this, "Bg2Brush");
}
