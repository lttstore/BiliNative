using System.Collections.Specialized;
using BiliNative.App.Controls;
using BiliNative.App.Models;
using BiliNative.App.Navigation;
using BiliNative.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;

namespace BiliNative.App.Pages;

/// <summary>Detail of a downloaded collection. Navigated with the group id as <see cref="NavigationArgs.Parameter"/>.</summary>
public sealed partial class DownloadCollectionPage : Page
{
    private readonly IDownloadStore _store = DownloadStores.Current;
    private readonly List<TextBlock> _tabLabels = [];
    private DownloadGroup? _group;
    private List<string> _tabNames = [];
    private int _selectedTab;
    private int _hoverTab = -1;

    public DownloadCollectionPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        var parameter = e.Parameter is NavigationArgs args ? args.Parameter : e.Parameter;
        _group = parameter is long id ? _store.FindGroup(id) : null;
        if (_group is null)
        {
            return;
        }

        _group.Items.CollectionChanged += OnItemsChanged;
        _store.Groups.CollectionChanged += OnGroupsChanged;

        TitleText.Text = _group.Title;
        SubtitleText.Text = _group.BadgeText is null
            ? "合集" + (string.IsNullOrEmpty(_group.UpName) ? "" : $" · UP主：{_group.UpName}")
            : "";
        BadgeText.Text = _group.BadgeText ?? "";
        BadgeHost.Visibility = string.IsNullOrEmpty(_group.BadgeText) ? Visibility.Collapsed : Visibility.Visible;
        SetCover(_group.CoverUri);
        Rebuild();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        XamlRoot.Changed += OnXamlRootChanged;
        UpdateColumns();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_group is not null)
        {
            _group.Items.CollectionChanged -= OnItemsChanged;
            _store.Groups.CollectionChanged -= OnGroupsChanged;
        }
        if (XamlRoot is not null)
        {
            XamlRoot.Changed -= OnXamlRootChanged;
        }
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => UpdateColumns();

    private void UpdateColumns() => GridLayout.Columns = Breakpoints.VideoGrid(XamlRoot?.Size.Width ?? 1400);

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Rebuild();

    private void OnGroupsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_group is not null && !_store.Groups.Contains(_group) && Frame is { CanGoBack: true } frame)
        {
            frame.GoBack();
        }
    }

    private void SetCover(string? uri)
    {
        if (string.IsNullOrEmpty(uri))
        {
            CoverImage.Fill = null;
            return;
        }
        var image = new BitmapImage { DecodePixelWidth = 320, DecodePixelType = DecodePixelType.Logical, UriSource = new Uri(uri) };
        CoverImage.Fill = new ImageBrush { ImageSource = image, Stretch = Stretch.UniformToFill };
    }

    /// <summary>Refreshes count, tabs and the visible items after the group's items changed.</summary>
    private void Rebuild()
    {
        if (_group is null)
        {
            return;
        }
        CountText.Text = $"{_group.Items.Count}个内容";

        _tabNames = _group.Items.Select(i => i.TabName).Where(n => !string.IsNullOrEmpty(n)).Select(n => n!).Distinct().ToList();
        _selectedTab = Math.Clamp(_selectedTab, 0, Math.Max(0, _tabNames.Count - 1));
        BuildTabs();
        ShowSelectedTab();
    }

    private void BuildTabs()
    {
        TabRow.Children.Clear();
        _tabLabels.Clear();
        TabRow.Visibility = _tabNames.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        for (var i = 0; i < _tabNames.Count; i++)
        {
            var index = i;
            var label = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 13,
                LineHeight = 30,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                Text = _tabNames[i],
            };
            var host = new Grid
            {
                Margin = new Thickness(0, 0, 40, 0),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Children = { label },
            };
            host.PointerEntered += (_, _) => { _hoverTab = index; UpdateTabColors(); };
            host.PointerExited += (_, _) => { _hoverTab = -1; UpdateTabColors(); };
            HandCursor.Apply(host);
            host.Tapped += (_, _) => { _selectedTab = index; UpdateTabColors(); ShowSelectedTab(); };
            _tabLabels.Add(label);
            TabRow.Children.Add(host);
        }
        UpdateTabColors();
    }

    private void UpdateTabColors()
    {
        var pink = ThemeBrushes.Get(this, "BrandPinkBrush");
        var muted = ThemeBrushes.Get(this, "Text3Brush");
        for (var i = 0; i < _tabLabels.Count; i++)
        {
            _tabLabels[i].Foreground = i == _selectedTab || i == _hoverTab ? pink : muted;
        }
    }

    private void ShowSelectedTab()
    {
        if (_group is null)
        {
            return;
        }
        IEnumerable<DownloadTask> items = _group.Items;
        if (_tabNames.Count > 0)
        {
            var name = _tabNames[_selectedTab];
            items = items.Where(i => i.TabName == name);
        }
        ItemsRepeater.ItemsSource = items.ToList();
    }

    private void OnElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is DownloadItemCard card)
        {
            card.OwnerGroup = _group;
        }
    }

    private void OnPlayAllClick(object sender, RoutedEventArgs e)
    {
        if (_group is not null)
        {
            DownloadActions.Play(_group);
        }
    }
}
