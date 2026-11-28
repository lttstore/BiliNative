using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using BiliNative.App.Controls;
using BiliNative.App.Models;
using BiliNative.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace BiliNative.App.Pages.Mine;

public enum DownloadSubTab
{
    Completed,
    Tasks,
}

/// <summary>离线缓存 tab: 已缓存视频 / 正在缓存 lists with their header options, sort and delete dialogs.</summary>
public sealed partial class MineDownloadTab : UserControl, IMineSearchable
{
    private readonly IDownloadStore _store = DownloadStores.Current;
    private readonly BiliMenu _groupMenu;
    private readonly BiliMenu _parallelMenu;
    private readonly BiliMenu _taskMenu;
    private DownloadSubTab _subTab = DownloadSubTab.Completed;
    private FrameworkElement? _hoverTab;
    private string _query = "";

    public MineDownloadTab()
    {
        InitializeComponent();
        CompletedRepeater.ItemsSource = _store.Groups;
        TasksRepeater.ItemsSource = _store.Tasks;

        _groupMenu = new BiliMenu(GroupMoreButton, MenuTrigger.Hover, GroupMenuItems, 140, MenuStyle.Select);
        _parallelMenu = new BiliMenu(ParallelButton, MenuTrigger.Hover, ParallelMenuItems, 180, MenuStyle.Select);
        _taskMenu = new BiliMenu(TaskMoreButton, MenuTrigger.Hover, TaskMenuItems, 140, MenuStyle.Select);
        BindOpenState(_groupMenu, GroupMoreButton);
        BindOpenState(_parallelMenu, ParallelButton);
        BindOpenState(_taskMenu, TaskMoreButton);

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        UpdateAll();
    }

    public DownloadSubTab SubTab
    {
        get => _subTab;
        set
        {
            _subTab = value;
            UpdateAll();
        }
    }

    /// <summary>Filters the downloaded videos by title; an empty query restores the tabs.</summary>
    public void Search(string query)
    {
        _query = query.Trim();
        UpdateAll();
    }

    private bool IsSearching => _query.Length > 0;

    private static void BindOpenState(BiliMenu menu, Button button)
        => menu.OpenChanged += open => VisualStateManager.GoToState(button, open ? "Open" : "Closed", true);

    #region Lifetime

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _store.Groups.CollectionChanged += OnListChanged;
        _store.Tasks.CollectionChanged += OnListChanged;
        _store.PropertyChanged += OnStoreChanged;
        XamlRoot.Changed += OnXamlRootChanged;
        UpdateAll();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _store.Groups.CollectionChanged -= OnListChanged;
        _store.Tasks.CollectionChanged -= OnListChanged;
        _store.PropertyChanged -= OnStoreChanged;
        if (XamlRoot is not null)
        {
            XamlRoot.Changed -= OnXamlRootChanged;
        }
    }

    private void OnListChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateAll();

    private void OnStoreChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IDownloadStore.ParallelCount))
        {
            ParallelButton.Tag = _store.ParallelCount.ToString();
        }
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => UpdateColumns();

    #endregion

    #region State

    private void UpdateAll()
    {
        var groups = _store.Groups;
        var tasks = _store.Tasks;
        var searching = IsSearching;
        var completedVisible = searching || _subTab == DownloadSubTab.Completed;

        CompletedTab.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
        TasksTab.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
        ResultCountText.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        CompletedOptions.Visibility = !searching && _subTab == DownloadSubTab.Completed ? Visibility.Visible : Visibility.Collapsed;
        TaskOptions.Visibility = !searching && _subTab == DownloadSubTab.Tasks ? Visibility.Visible : Visibility.Collapsed;

        TaskCountPill.Visibility = tasks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TaskCountText.Text = tasks.Count.ToString();
        ParallelButton.Tag = _store.ParallelCount.ToString();

        GroupSortButton.IsEnabled = groups.Count > 0;
        GroupMoreButton.IsEnabled = groups.Count > 0;
        PlayAllButton.IsEnabled = groups.Count > 0;
        TaskSortButton.IsEnabled = tasks.Count > 0;

        IReadOnlyList<DownloadGroup> shown = groups;
        if (searching)
        {
            shown = groups.Where(g => g.Title.Contains(_query, StringComparison.OrdinalIgnoreCase)).ToList();
            CompletedRepeater.ItemsSource = shown;
            ResultCountText.Text = $"{shown.Count} 结果";
        }
        else if (!ReferenceEquals(CompletedRepeater.ItemsSource, groups))
        {
            CompletedRepeater.ItemsSource = groups;
        }

        CompletedPanel.Visibility = completedVisible ? Visibility.Visible : Visibility.Collapsed;
        TasksPanel.Visibility = completedVisible ? Visibility.Collapsed : Visibility.Visible;
        CompletedEmpty.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CompletedRepeater.Visibility = shown.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        TasksEmpty.Visibility = tasks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TasksRepeater.Visibility = tasks.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        // Room for the collection stack above the first row.
        var firstRowCollection = shown.Take(5).Any(g => g.IsCollection);
        CompletedGridHost.Padding = new Thickness(40, firstRowCollection ? 20 : 6, 40, 20);

        UpdateTabColors();
        UpdateColumns();
    }

    private void UpdateColumns()
    {
        var width = XamlRoot?.Size.Width ?? 1400;
        var columns = Breakpoints.VideoGrid(width);
        CompletedLayout.Columns = columns;
        TasksLayout.Columns = columns;
    }

    private void UpdateTabColors()
    {
        var pink = ThemeBrushes.Get(this, "BrandPinkBrush");
        var muted = ThemeBrushes.Get(this, "Text3Brush");
        CompletedTabText.Foreground = _subTab == DownloadSubTab.Completed || ReferenceEquals(_hoverTab, CompletedTab) ? pink : muted;
        TasksTabText.Foreground = _subTab == DownloadSubTab.Tasks || ReferenceEquals(_hoverTab, TasksTab) ? pink : muted;
    }

    private void OnSubTabPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _hoverTab = (FrameworkElement)sender;
        UpdateTabColors();
    }

    private void OnSubTabPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _hoverTab = null;
        UpdateTabColors();
    }

    private void OnCompletedTabTapped(object sender, TappedRoutedEventArgs e) => SubTab = DownloadSubTab.Completed;

    private void OnTasksTabTapped(object sender, TappedRoutedEventArgs e) => SubTab = DownloadSubTab.Tasks;

    #endregion

    #region Menus

    private IReadOnlyList<BiliMenuItem> GroupMenuItems() =>
    [
        new("全部删除", ConfirmDeleteAllGroups, IsDanger: true, IconGlyph: "CommonDelete"),
    ];

    private IReadOnlyList<BiliMenuItem> ParallelMenuItems() =>
    [
        new("1个", () => _store.SetParallelCount(1)),
        new("2个", () => _store.SetParallelCount(2), Suffix: "（大会员专享）"),
        new("3个", () => _store.SetParallelCount(3), Suffix: "（大会员专享）"),
    ];

    private IReadOnlyList<BiliMenuItem> TaskMenuItems()
    {
        var any = _store.Tasks.Count > 0;
        return
        [
            new("全部开始", _store.StartAll, IsEnabled: any),
            new("全部暂停", _store.PauseAll, IsEnabled: any),
            new("全部删除", ConfirmDeleteAllTasks, IsDanger: true, IsEnabled: any),
        ];
    }

    private async void ConfirmDeleteAllGroups()
    {
        if (await BiliDialog.ConfirmAsync(this, "确认删除所有缓存吗？", "清空", "已缓存视频被删除以后将不能恢复！"))
        {
            _store.DeleteAllGroups();
        }
    }

    private async void ConfirmDeleteAllTasks()
    {
        if (await BiliDialog.ConfirmAsync(this, "确认删除所有下载任务吗？", "清空"))
        {
            _store.DeleteAllTasks();
        }
    }

    private void OnPlayAllClick(object sender, RoutedEventArgs e)
    {
        if (_store.Groups.Count > 0)
        {
            DownloadActions.Play(_store.Groups[0]);
        }
    }

    #endregion

    #region Sorting

    private async void OnGroupSortClick(object sender, RoutedEventArgs e)
        => await ShowSortAsync("视频排序", _store.Groups.ToList(), _store.SortGroups);

    private async void OnTaskSortClick(object sender, RoutedEventArgs e)
        => await ShowSortAsync("下载排序", _store.Tasks.ToList(), _store.SortTasks);

    private async Task ShowSortAsync<T>(string title, List<T> original, Action<IReadOnlyList<T>> apply)
        where T : DownloadEntry
    {
        var working = new ObservableCollection<T>(original);
        var grid = new GridView
        {
            Width = 520,
            MaxHeight = 280,
            ItemsSource = working,
            ItemTemplate = (DataTemplate)Resources["SortItemTemplate"],
            ItemContainerStyle = (Style)Resources["SortItemStyle"],
            SelectionMode = ListViewSelectionMode.None,
            CanDragItems = true,
            CanReorderItems = true,
            AllowDrop = true,
        };
        var body = new StackPanel
        {
            Children =
            {
                new TextBlock
                {
                    Margin = new Thickness(0, 0, 0, 16),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Foreground = ThemeBrushes.Get(this, "Text2Brush"),
                    Text = "拖动进行排序",
                },
                grid,
            },
        };
        var dialog = new BiliDialog
        {
            Title = title,
            DialogWidth = 580,
            ConfirmText = "确定",
            Body = body,
            IsConfirmEnabled = false,
        };
        working.CollectionChanged += (_, _) => dialog.IsConfirmEnabled = !working.SequenceEqual(original);

        if (await dialog.ShowAsync(this))
        {
            apply(working.ToList());
        }
    }

    #endregion
}
