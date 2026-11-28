using BiliNative.App.Controls;
using BiliNative.App.Models;
using BiliNative.Network.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BiliNative.App.Pages.Home;

/// <summary>Home 热门 tab: 综合热门, 每周必看, 入站必刷 and 排行榜 sub pages, each loaded on first view and kept.</summary>
public sealed partial class HomeHotsPage : Page
{
    private const int PopularPageSize = 40;
    private const int SkeletonCount = 20;

    // 排行榜 categories: video regions use the ranking region id, season categories their PGC season type.
    private static readonly (string Name, int RegionId, int SeasonType)[] RankingCategories =
    [
        ("全站", 0, 0),
        ("番剧", 0, 1),
        ("国创", 0, 4),
        ("纪录片", 0, 3),
        ("电影", 0, 2),
        ("电视剧", 0, 5),
        ("动画", 1005, 0),
        ("游戏", 1008, 0),
        ("鬼畜", 1007, 0),
        ("音乐", 1003, 0),
        ("舞蹈", 1004, 0),
        ("影视", 1001, 0),
        ("娱乐", 1002, 0),
        ("知识", 1010, 0),
        ("科技数码", 1012, 0),
        ("美食", 1020, 0),
        ("汽车", 1013, 0),
        ("时尚美妆", 1014, 0),
        ("体育运动", 1018, 0),
        ("动物", 1024, 0),
    ];

    private readonly HomeFeedGrid[] _grids;
    private IReadOnlyList<WeeklyIssue> _issues = [];
    private int _issueNumber;

    public HomeHotsPage()
    {
        InitializeComponent();
        _grids = [AllGrid, WeeklyGrid, PreciousGrid, RankingGrid];
        foreach (var grid in _grids)
        {
            grid.SkeletonCount = SkeletonCount;
        }

        SubTabs.SetItems(["综合热门", "每周必看", "入站必刷", "排行榜"]);
        SubTabs.SelectedIndex = 0;
        SubTabs.SelectionChanged += (_, index) => ShowSubPage(index);

        RankingTabs.SetItems(RankingCategories.Select(category => category.Name));
        RankingTabs.SelectedIndex = 0;
        RankingTabs.SelectionChanged += (_, index) => LoadRanking(index);

        _ = new BiliMenu(IssueButton, MenuTrigger.Hover, GetIssueMenuItems, 240, MenuStyle.Select, maxHeight: 274);
        Loaded += (_, _) => EnsureLoaded(SubTabs.SelectedIndex);
    }

    private void ShowSubPage(int index)
    {
        for (var i = 0; i < _grids.Length; i++)
        {
            _grids[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        }
        WeeklyActions.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        RankingNote.Visibility = index == 3 && RankingNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        RankingTabs.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;
        Scroller.ChangeView(null, 0, null, true);
        EnsureLoaded(index);
    }

    private void EnsureLoaded(int index)
    {
        if (_grids[index].HasList)
        {
            return;
        }
        switch (index)
        {
            case 0:
                AllGrid.Load(CreatePopularPager, null);
                break;
            case 1:
                WeeklyGrid.Load(CreateWeeklyPager, null);
                break;
            case 2:
                PreciousGrid.Load(CreatePreciousPager, null);
                break;
            case 3:
                LoadRanking(RankingTabs.SelectedIndex);
                break;
        }
    }

    private static HomeGridPager CreatePopularPager()
    {
        var page = 1;
        var seen = new HashSet<long>();
        return async cancellationToken =>
        {
            var result = await App.Bili.Popular.GetPopularAsync(page, PopularPageSize, cancellationToken);
            page++;
            var items = result.Items.Where(video => seen.Add(video.Aid)).Select(object (video) => HomeCards.Video(video)).ToList();
            return new HomeGridPage(items, result.NoMore);
        };
    }

    // The issue list is loaded together with the first issue so a failure of either is retried from the grid.
    private HomeGridPager CreateWeeklyPager() => async cancellationToken =>
    {
        if (_issues.Count == 0)
        {
            var issues = await App.Bili.Popular.GetWeeklyIssuesAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            _issues = issues;
            _issueNumber = issues.FirstOrDefault()?.Number ?? 0;
        }
        if (_issueNumber == 0)
        {
            return new HomeGridPage([], true);
        }
        var issue = await App.Bili.Popular.GetWeeklyIssueAsync(_issueNumber, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        IssueLabel.Text = issue.Label;
        WeeklyReminder.Text = issue.Reminder ?? string.Empty;
        var items = issue.Videos
            .Select(object (video) => HomeCards.Video(video.Video, note: video.Note ?? string.Empty))
            .ToList();
        return new HomeGridPage(items, true);
    };

    private IReadOnlyList<BiliMenuItem> GetIssueMenuItems()
        => _issues
            .Select(issue => new BiliMenuItem(issue.Name, () => SelectIssue(issue.Number), IsSelected: issue.Number == _issueNumber))
            .ToList();

    private void SelectIssue(int number)
    {
        if (number == _issueNumber)
        {
            return;
        }
        _issueNumber = number;
        Scroller.ChangeView(null, 0, null, true);
        WeeklyGrid.Reload();
    }

    private static HomeGridPager CreatePreciousPager() => async cancellationToken =>
    {
        var collection = await App.Bili.Popular.GetPreciousAsync(cancellationToken);
        var items = collection.Videos
            .Select(object (video) => HomeCards.Video(video.Video, note: video.Note ?? string.Empty, noteStyle: HotNoteStyle.Achievement))
            .ToList();
        return new HomeGridPage(items, true);
    };

    private void LoadRanking(int index)
    {
        if (index < 0 || index >= RankingCategories.Length)
        {
            return;
        }
        var (_, regionId, seasonType) = RankingCategories[index];
        Scroller.ChangeView(null, 0, null, true);
        RankingGrid.Load(
            () => async cancellationToken =>
            {
                List<object> items;
                string? note;
                if (seasonType > 0)
                {
                    var ranking = await App.Bili.Popular.GetSeasonRankingAsync(seasonType, cancellationToken);
                    note = ranking.Note;
                    items = ranking.Seasons
                        .Select(object (season, i) => HomeCards.Season(season, MediaCardShape.Horizontal, i + 1))
                        .ToList();
                }
                else
                {
                    var ranking = await App.Bili.Popular.GetRankingAsync(regionId, cancellationToken);
                    note = ranking.Note;
                    items = ranking.Videos.Select(object (video, i) => HomeCards.Video(video, i + 1)).ToList();
                }
                cancellationToken.ThrowIfCancellationRequested();
                ShowRankingNote(note);
                return new HomeGridPage(items, true);
            },
            seasonType > 0 ? MediaCardShape.Horizontal : null);
    }

    private void ShowRankingNote(string? note)
    {
        RankingNote.Text = note ?? string.Empty;
        RankingNote.Visibility = SubTabs.SelectedIndex == 3 && RankingNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
