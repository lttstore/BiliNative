using System.Globalization;
using BiliNative.App.Services;
using BiliNative.Network.Media;
using BiliNative.App.Models;
using BiliNative.App.Navigation;
using BiliNative.App.Pages.Mine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace BiliNative.App.Pages;

/// <summary>我的: user card, sticky tab row (历史记录 / 离线缓存 / 我的收藏 / 稍后再看) and the tab content.</summary>
public sealed partial class MinePage : Page
{
    /// <summary>Navigation parameter: 离线缓存 tab, 已缓存视频.</summary>
    public const string DownloadParameter = "download";

    /// <summary>Navigation parameter: 离线缓存 tab, 正在缓存.</summary>
    public const string DownloadTasksParameter = "download-tasks";

    private const int HistoryTab = 0;
    private const int DownloadTab = 1;
    private const int FavoriteTab = 2;
    private const int WatchLaterTab = 3;

    private static readonly string[] SearchPlaceholders =
    [
        "搜索你的历史记录",
        "搜索你的离线缓存",
        "搜索你的收藏内容",
        "",
    ];

    private readonly FrameworkElement?[] _tabs = new FrameworkElement?[4];
    private int _selectedTab = -1;

    public MinePage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            AccountService.Changed += ApplyAccount;
            ApplyAccount();
            // A profile or counter request that failed earlier is repeated whenever the page is opened.
            if (AccountService.NeedsRefresh)
            {
                _ = AccountService.RefreshAsync();
            }
        };
        Unloaded += (_, _) => AccountService.Changed -= ApplyAccount;

        NavTabs.SetItems(["历史记录", "离线缓存", "我的收藏", "稍后再看"]);
        NavTabs.SelectionChanged += (_, index) => SelectTab(index);
        SearchBox.QueryConfirmed += (_, query) =>
        {
            if (_selectedTab >= 0 && _tabs[_selectedTab] is IMineSearchable searchable)
            {
                searchable.Search(query);
            }
        };
        SelectTab(HistoryTab);
    }

    /// <summary>Profile shown in the user card.</summary>
    public MineProfile Profile
    {
        get => UserCard.Profile;
        set => UserCard.Profile = value;
    }

    private void ApplyAccount()
    {
        UpdateWatchLaterActions();
        if (AccountService.Profile is not { } profile)
        {
            UserCard.Profile = MineProfile.LoggedOut;
            return;
        }
        var stat = AccountService.Stat;
        UserCard.Profile = new MineProfile(
            true,
            profile.Name,
            profile.FaceUrl is { Length: > 0 } face ? BiliImageUrl.Resize(face, 204, 204) : null,
            profile.Level,
            profile.IsVip,
            profile.VipExpiresAt,
            profile.BCoins.ToString("0.##", CultureInfo.InvariantCulture),
            profile.Coins.ToString("0.##", CultureInfo.InvariantCulture),
            stat?.DynamicCount.ToString(CultureInfo.InvariantCulture) ?? "-",
            stat?.Following.ToString(CultureInfo.InvariantCulture) ?? "-",
            stat?.Follower.ToString(CultureInfo.InvariantCulture) ?? "-");
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        var parameter = e.Parameter is NavigationArgs args ? args.Parameter : e.Parameter;
        if (parameter is DownloadParameter or DownloadTasksParameter)
        {
            SelectTab(DownloadTab);
            if (_tabs[DownloadTab] is MineDownloadTab download)
            {
                SearchBox.Clear();
                download.Search("");
                download.SubTab = parameter is DownloadTasksParameter ? DownloadSubTab.Tasks : DownloadSubTab.Completed;
            }
        }
    }

    private void SelectTab(int index)
    {
        if (index == _selectedTab)
        {
            return;
        }
        _selectedTab = index;
        NavTabs.SelectedIndex = index;

        foreach (var tab in _tabs)
        {
            (tab as IMineSearchable)?.Search("");
        }
        SearchBox.Clear();

        _tabs[index] ??= index switch
        {
            DownloadTab => new MineDownloadTab(),
            FavoriteTab => new MineFavoriteTab(),
            WatchLaterTab => CreateWatchLaterTab(),
            _ => new MineHistoryTab(),
        };
        TabHost.Content = _tabs[index];

        var hasSearch = index != WatchLaterTab;
        SearchBox.Visibility = hasSearch ? Visibility.Visible : Visibility.Collapsed;
        SearchBox.PlaceholderText = SearchPlaceholders[index];
        WatchLaterActions.Visibility = index == WatchLaterTab ? Visibility.Visible : Visibility.Collapsed;

        Scroller.ChangeView(null, 0, null, true);
    }

    private MineWatchLaterTab CreateWatchLaterTab()
    {
        var tab = new MineWatchLaterTab();
        tab.StateChanged += UpdateWatchLaterActions;
        return tab;
    }

    private void UpdateWatchLaterActions()
    {
        var enabled = _tabs[WatchLaterTab] is MineWatchLaterTab { CanAct: true };
        ClearButton.IsEnabled = enabled;
        RemoveWatchedButton.IsEnabled = enabled;
        PlayAllButton.IsEnabled = enabled;
    }

    private async void OnClearClick(object sender, RoutedEventArgs e)
    {
        if (_tabs[WatchLaterTab] is MineWatchLaterTab tab)
        {
            await tab.ClearAsync();
        }
    }

    private async void OnRemoveWatchedClick(object sender, RoutedEventArgs e)
    {
        if (_tabs[WatchLaterTab] is MineWatchLaterTab tab)
        {
            await tab.RemoveWatchedAsync();
        }
    }

    private void OnPlayAllClick(object sender, RoutedEventArgs e)
    {
        if (_tabs[WatchLaterTab] is MineWatchLaterTab tab)
        {
            tab.PlayAll();
        }
    }

    /// <summary>Keeps the tab row pinned to the top of the scroll area once the user card has scrolled away.</summary>
    private void OnScrollViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        var naturalTop = Wrapper.RowDefinitions[0].ActualHeight + Nav.Margin.Top;
        NavShift.Y = Math.Max(0, Scroller.VerticalOffset - naturalTop);
    }
}
