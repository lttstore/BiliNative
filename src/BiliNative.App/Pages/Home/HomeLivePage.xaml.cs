using BiliNative.App.Models;
using BiliNative.App.Services;
using BiliNative.Network.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BiliNative.App.Pages.Home;

/// <summary>Home 直播 tab: parent area tabs, collapsible sub-area row and the live room grid.</summary>
public sealed partial class HomeLivePage : Page
{
    private const int PageSize = 20;
    private const double SubAreaRowHeight = 28;

    private IReadOnlyList<LiveAreaGroup> _groups = [];
    private LiveAreaGroup? _group;
    private bool _areasLoading;
    private bool _expanded;

    public HomeLivePage()
    {
        InitializeComponent();
        Rooms.SkeletonCount = PageSize;
        ParentTabs.SelectionChanged += (_, index) => SelectGroup(index);
        SubAreaTabs.SelectionChanged += (_, index) => SelectArea(index);
        SubAreaTabs.SizeChanged += (_, _) => UpdateExpandButton();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!Rooms.HasList)
        {
            LoadRooms(0, 0);
        }
        if (_groups.Count == 0)
        {
            _ = LoadAreasAsync();
        }
    }

    private async Task LoadAreasAsync()
    {
        if (_areasLoading)
        {
            return;
        }
        _areasLoading = true;
        try
        {
            var groups = (await App.Bili.Live.GetAreasAsync()).Where(group => group.Areas.Count > 0 || group.Id == 0).ToList();
            if (groups.Count == 0)
            {
                return;
            }

            // 推荐 lists hot areas of other parents; its own rooms come first as 全部.
            if (groups[0].Id == 0)
            {
                groups[0] = groups[0] with { Areas = [new LiveArea(0, 0, "全部"), .. groups[0].Areas] };
            }
            _groups = groups;
            ParentTabs.SetItems(groups.Select(group => group.Name));
            ParentTabs.SelectedIndex = 0;
            ShowGroup(groups[0]);
            AreaPanel.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            AppLog.Write("live", $"loading the areas failed: {ex.Message}");
        }
        finally
        {
            _areasLoading = false;
        }
    }

    private void ShowGroup(LiveAreaGroup group)
    {
        _group = group;
        _expanded = false;
        SubAreaTabs.SetItems(group.Areas.Select(area => area.Name));
        SubAreaTabs.SelectedIndex = 0;
        ApplyExpanded();
    }

    private void SelectGroup(int index)
    {
        if (index < 0 || index >= _groups.Count)
        {
            return;
        }
        ShowGroup(_groups[index]);
        if (_groups[index].Areas.FirstOrDefault() is { } first)
        {
            LoadRooms(first.ParentId, first.Id);
        }
    }

    private void SelectArea(int index)
    {
        if (_group?.Areas is { } areas && index >= 0 && index < areas.Count)
        {
            LoadRooms(areas[index].ParentId, areas[index].Id);
        }
    }

    private void LoadRooms(int parentAreaId, int areaId) => Rooms.Load(() => CreatePager(parentAreaId, areaId), MediaCardShape.Live);

    // Rooms move between pages while their popularity changes, so rooms already shown are dropped.
    private static HomeGridPager CreatePager(int parentAreaId, int areaId)
    {
        var page = 1;
        var seen = new HashSet<long>();
        return async cancellationToken =>
        {
            var result = await App.Bili.Live.GetRoomsAsync(parentAreaId, areaId, page, PageSize, cancellationToken);
            page++;
            var items = result.Rooms.Where(room => seen.Add(room.RoomId)).Select(object (room) => HomeCards.Live(room)).ToList();
            return new HomeGridPage(items, !result.HasMore);
        };
    }

    private void OnExpandClick(object sender, RoutedEventArgs e)
    {
        _expanded = !_expanded;
        ApplyExpanded();
    }

    private void ApplyExpanded()
    {
        SubAreaClip.Height = _expanded ? double.NaN : SubAreaRowHeight;
        ExpandRotation.Angle = _expanded ? 180 : 0;
        UpdateExpandButton();
    }

    private void UpdateExpandButton()
        => ExpandButton.Visibility = SubAreaTabs.Panel.ContentHeight > SubAreaRowHeight + 5 ? Visibility.Visible : Visibility.Collapsed;
}
