using BiliNative.App.Controls;
using BiliNative.App.Navigation;
using BiliNative.App.Pages.Home;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace BiliNative.App.Pages;

/// <summary>Home container: 直播 / 推荐 / 热门 / 追番 / 影视 tabs in the header slot, 推荐 selected on start.</summary>
public sealed partial class HomePage : Page, IShellPage
{
    private static readonly (string Label, Type Page)[] Tabs =
    [
        ("直播", typeof(HomeLivePage)),
        ("推荐", typeof(HomeRecommendPage)),
        ("热门", typeof(HomeHotsPage)),
        ("追番", typeof(HomeBangumiPage)),
        ("影视", typeof(HomePgcPage)),
    ];

    private readonly HeaderTabStrip _tabs = new();

    public HomePage()
    {
        InitializeComponent();
        _tabs.SetItems(Tabs.Select(t => t.Label));
        _tabs.SelectionChanged += (_, index) => ShowTab(index);
        _tabs.SelectedIndex = 1;
        ShowTab(1);
    }

    public FrameworkElement? HeaderContent => _tabs;

    public IEnumerable<FrameworkElement> HeaderInteractiveElements => [_tabs.HitTestArea];

    private void ShowTab(int index)
    {
        TabFrame.Navigate(Tabs[index].Page, null, new SuppressNavigationTransitionInfo());
        TabFrame.BackStack.Clear();
    }
}
