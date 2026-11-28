using BiliNative.App.Pages;

namespace BiliNative.App.Navigation;

/// <summary>Sidebar entry a route highlights.</summary>
public enum SidebarSection
{
    None,
    Home,
    Selected,
    Dynamic,
    Mine,
    Settings,
}

/// <param name="IsSubPage">Sub pages enable the sidebar back button (router meta.isSubPage).</param>
public sealed record AppRoute(string Name, Type PageType, SidebarSection Section, bool IsSubPage = false);

/// <summary>Top-level routes of the main window (see docs/ui-spec/02-main-window.md section 2).</summary>
public static class AppRoutes
{
    public static readonly AppRoute Home = new("Home", typeof(HomePage), SidebarSection.Home);
    public static readonly AppRoute Selected = new("Selected", typeof(SelectedPage), SidebarSection.Selected);
    public static readonly AppRoute Dynamic = new("Dynamic", typeof(DynamicPage), SidebarSection.Dynamic);
    public static readonly AppRoute Mine = new("Mine", typeof(MinePage), SidebarSection.Mine);
    public static readonly AppRoute MineDownloadCollection = new("MineDownloadCollection", typeof(DownloadCollectionPage), SidebarSection.Mine, IsSubPage: true);
    public static readonly AppRoute Settings = new("Settings", typeof(SettingsPage), SidebarSection.Settings, IsSubPage: true);

    /// <summary>Search results; the navigation parameter is the keyword.</summary>
    public static readonly AppRoute Search = new("Search", typeof(SearchPage), SidebarSection.None, IsSubPage: true);

    /// <summary>A user's space; the navigation parameter is the user's mid (<see cref="long"/>).</summary>
    public static readonly AppRoute Space = new("Space", typeof(SpacePage), SidebarSection.None, IsSubPage: true);

    public static readonly IReadOnlyList<AppRoute> All = [Home, Selected, Dynamic, Mine, MineDownloadCollection, Settings, Search, Space];

    public static AppRoute? FromPageType(Type pageType) => All.FirstOrDefault(r => r.PageType == pageType);
}
