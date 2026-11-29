using BiliNative.App.Controls;
using BiliNative.App.Models;
using BiliNative.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace BiliNative.App.Player.Controls;

/// <summary>True when a download of <paramref name="kind"/> already exists for the part.</summary>
public delegate bool CachedPartLookup(long cid, MediaKind kind);

/// <summary>
/// 离线缓存 dialog: quality choice (with 「仅下载音频」), part selection and the download / 我的下载 buttons.
/// A part is 已缓存 when a download of the chosen kind exists for it: video downloads for the qualities,
/// audio-only downloads for 「仅下载音频」.
/// </summary>
public sealed partial class OfflineCacheDialog : UserControl
{
    /// <summary>Last chosen quality for this session (AppLoadQnSelect in the official client).</summary>
    private static int? s_rememberedQn;

    private readonly HashSet<long> _selected = [];
    private readonly HashSet<long> _cached = [];
    private readonly Dictionary<long, Border> _items = [];
    private VideoDetail? _detail;
    private CachedPartLookup? _isCached;
    private long _currentCid;
    private int? _qn;
    private bool _audioOnly;
    private bool _selectAllHovered;

    public OfflineCacheDialog()
    {
        InitializeComponent();
        ThemeBrushes.Track(this, () =>
        {
            BuildQualityItems();
            Refresh();
        });
    }

    /// <summary>「下载(N)」 with the chosen quality and parts.</summary>
    public event EventHandler<OfflineCacheSelection>? DownloadConfirmed;

    /// <summary>「我的下载」.</summary>
    public event EventHandler? MyDownloadsRequested;

    public event EventHandler? CloseRequested;

    public bool IsDropdownOpen => QualityDropdown.Visibility == Visibility.Visible;

    /// <summary>Prepares the dialog for <paramref name="detail"/>; the part being played is pre-selected unless cached.</summary>
    public void Show(VideoDetail detail, long currentCid, CachedPartLookup isCached)
    {
        _detail = detail;
        _isCached = isCached;
        _audioOnly = false;
        _qn = DefaultQuality(detail);
        _selected.Clear();
        _currentCid = (detail.Parts.FirstOrDefault(p => p.Cid == currentCid) ?? detail.Parts.FirstOrDefault())?.Cid ?? 0;
        UpdateCached();
        if (_currentCid != 0 && !_cached.Contains(_currentCid))
        {
            _selected.Add(_currentCid);
        }
        CloseDropdown();
        BuildEpisodes();
        BuildQualityItems();
        Refresh();
    }

    private MediaKind Kind => _audioOnly ? MediaKind.AudioOnly : MediaKind.Video;

    private void UpdateCached()
    {
        _cached.Clear();
        foreach (var part in _detail?.Parts ?? [])
        {
            if (_isCached?.Invoke(part.Cid, Kind) == true)
            {
                _cached.Add(part.Cid);
            }
        }
    }

    /// <summary>
    /// Switches between video and audio-only: the 已缓存 marks follow the new kind, selections that became cached
    /// are dropped, and the playing part stays selected when it was selected or could not be selected before.
    /// </summary>
    private void SetAudioOnly(bool audioOnly)
    {
        if (_audioOnly == audioOnly)
        {
            return;
        }
        var keepCurrent = _selected.Contains(_currentCid) || _cached.Contains(_currentCid);
        _audioOnly = audioOnly;
        UpdateCached();
        _selected.ExceptWith(_cached);
        if (keepCurrent && _currentCid != 0 && !_cached.Contains(_currentCid))
        {
            _selected.Add(_currentCid);
        }
    }

    private static int? DefaultQuality(VideoDetail detail)
    {
        var qns = detail.Qualities.Select(q => q.Qn).ToList();
        if (detail.IsVipUser && s_rememberedQn is { } remembered && qns.Contains(remembered))
        {
            return remembered;
        }
        var free = qns.Where(qn => !OfflineQualityNames.NeedVip(qn)).ToList();
        if (free.Count == 0)
        {
            return qns.Count > 0 ? qns[0] : null;
        }
        return s_rememberedQn is { } limit && free.Any(qn => qn <= limit)
            ? free.Where(qn => qn <= limit).Max()
            : free.Max();
    }

    #region Quality dropdown

    private void BuildQualityItems()
    {
        QualityItems.Children.Clear();
        if (_detail is null)
        {
            return;
        }
        foreach (var qn in _detail.Qualities.Select(q => q.Qn))
        {
            var needVip = OfflineQualityNames.NeedVip(qn);
            var enabled = !needVip || _detail.IsVipUser;
            QualityItems.Children.Add(CreateQualityItem(OfflineQualityNames.Get(qn), needVip, enabled, () =>
            {
                _qn = qn;
                s_rememberedQn = qn;
                SetAudioOnly(false);
            }));
        }
        QualityItems.Children.Add(new Border
        {
            Height = 1,
            Margin = new Thickness(0, 6, 0, 6),
            Background = ThemeBrushes.Get(this, "LineRegularBrush"),
        });
        QualityItems.Children.Add(CreateQualityItem("仅下载音频", false, true, () => SetAudioOnly(true)));
    }

    /// <summary>app-download--qn-item: 35 high, padding 0 8, 14px text2, hover graph_bg_thick.</summary>
    private Grid CreateQualityItem(string text, bool needVip, bool enabled, Action select)
    {
        var item = new Grid
        {
            Height = 35,
            Padding = new Thickness(8, 0, 8, 0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            ColumnSpacing = 16,
            Opacity = enabled ? 1 : 0.6,
            BackgroundTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(200) },
        };
        item.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        item.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        item.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 14,
            LineHeight = 22,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemeBrushes.Get(this, "Text2Brush"),
        });
        if (needVip)
        {
            var badge = new Border
            {
                Height = 20,
                Padding = new Thickness(4, 2, 4, 2),
                CornerRadius = new CornerRadius(4),
                VerticalAlignment = VerticalAlignment.Center,
                Background = ThemeBrushes.Get(this, "BrandPinkBrush"),
                Child = new TextBlock
                {
                    Text = "大会员",
                    FontSize = 12,
                    LineHeight = 16,
                    LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                    Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                },
            };
            Grid.SetColumn(badge, 1);
            item.Children.Add(badge);
        }
        if (enabled)
        {
            HandCursor.Apply(item);
            item.PointerEntered += (_, _) => item.Background = ThemeBrushes.Get(this, "GraphBgThickBrush");
            item.PointerExited += (_, _) => item.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            item.Tapped += (_, e) =>
            {
                select();
                CloseDropdown();
                Refresh();
                e.Handled = true;
            };
        }
        else
        {
            item.Tapped += (_, e) => e.Handled = true;
        }
        return item;
    }

    private void OnQualitySelectClick(object sender, RoutedEventArgs e)
    {
        if (IsDropdownOpen)
        {
            CloseDropdown();
        }
        else
        {
            QualityDropdown.Visibility = Visibility.Visible;
            QualityArrowRotation.Angle = 180;
        }
    }

    public void CloseDropdown()
    {
        QualityDropdown.Visibility = Visibility.Collapsed;
        QualityArrowRotation.Angle = 0;
    }

    private void OnBoxTapped(object sender, TappedRoutedEventArgs e)
    {
        if (IsDropdownOpen && !IsWithin(e.OriginalSource as DependencyObject, QualitySelect))
        {
            CloseDropdown();
        }
    }

    private static bool IsWithin(DependencyObject? element, DependencyObject ancestor)
    {
        for (var current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current == ancestor)
            {
                return true;
            }
        }
        return false;
    }

    #endregion

    #region Episodes

    private void BuildEpisodes()
    {
        EpisodeList.Children.Clear();
        _items.Clear();
        if (_detail is null)
        {
            return;
        }
        foreach (var part in _detail.Parts)
        {
            var item = new Border
            {
                Height = 42,
                Padding = new Thickness(10, 0, 60, 0),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
            };
            var grid = new Grid();
            grid.Children.Add(new TextBlock
            {
                Text = $"P{part.Page} {part.Title}",
                FontSize = 14,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            grid.Children.Add(new Border
            {
                Padding = new Thickness(4, 0, 4, 0),
                Margin = new Thickness(0, 10, -50, 0),
                CornerRadius = new CornerRadius(4),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Background = ThemeBrushes.Get(this, "GraphMediumBrush"),
                Child = new TextBlock { Text = "已缓存", FontSize = 12, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) },
            });
            item.Child = grid;
            item.PointerEntered += (_, _) => { item.Tag = (part, true); StyleItem(item); };
            item.PointerExited += (_, _) => { item.Tag = (part, false); StyleItem(item); };
            item.Tapped += (_, _) =>
            {
                if (_cached.Contains(part.Cid))
                {
                    return;
                }
                if (!_selected.Remove(part.Cid))
                {
                    _selected.Add(part.Cid);
                }
                Refresh();
            };
            item.Tag = (part, false);
            _items[part.Cid] = item;
            EpisodeList.Children.Add(item);
        }
    }

    private void StyleItem(Border item)
    {
        var (part, hovered) = ((VideoPart, bool))item.Tag;
        var children = ((Grid)item.Child).Children;
        var text = (TextBlock)children[0];
        var cached = _cached.Contains(part.Cid);
        children[1].Visibility = cached ? Visibility.Visible : Visibility.Collapsed;
        HandCursor.SetIsEnabled(item, !cached);
        if (cached)
        {
            item.Background = ThemeBrushes.Get(this, "GraphBgRegularBrush");
            item.BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            text.Foreground = ThemeBrushes.Get(this, "Text3Brush");
            return;
        }
        text.Foreground = ThemeBrushes.Get(this, "Text1Brush");
        if (_selected.Contains(part.Cid))
        {
            var pink = ((SolidColorBrush)ThemeBrushes.Get(this, "BrandPinkBrush")).Color;
            item.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x1A, pink.R, pink.G, pink.B));
            item.BorderBrush = ThemeBrushes.Get(this, "BrandPinkBrush");
        }
        else
        {
            item.Background = ThemeBrushes.Get(this, hovered ? "GraphWeakBrush" : "GraphBgThickBrush");
            item.BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
    }

    private IEnumerable<VideoPart> SelectableParts => _detail?.Parts.Where(p => !_cached.Contains(p.Cid)) ?? [];

    private bool AllSelected => SelectableParts.Any() && SelectableParts.All(p => _selected.Contains(p.Cid));

    private void OnSelectAllClick(object sender, RoutedEventArgs e)
    {
        if (AllSelected)
        {
            _selected.Clear();
        }
        else
        {
            foreach (var part in SelectableParts)
            {
                _selected.Add(part.Cid);
            }
        }
        Refresh();
    }

    private void OnSelectAllPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _selectAllHovered = true;
        RefreshSelectAll();
    }

    private void OnSelectAllPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _selectAllHovered = false;
        RefreshSelectAll();
    }

    #endregion

    private void Refresh()
    {
        if (_detail is null)
        {
            return;
        }
        QualitySelectText.Text = _audioOnly ? "仅下载音频" : _qn is { } qn ? OfflineQualityNames.Get(qn) : string.Empty;
        foreach (var item in _items.Values)
        {
            StyleItem(item);
        }
        RefreshSelectAll();

        var count = _selected.Count;
        DownloadButton.Content = $"下载({count})";
        DownloadButton.IsEnabled = count > 0 && (_audioOnly || _qn is not null);
        if (DownloadButton.IsEnabled)
        {
            DownloadButton.Background = ThemeBrushes.Get(this, "BrandPinkBrush");
        }
        else
        {
            DownloadButton.Background = ThemeBrushes.Get(this, "Text3Brush");
        }
    }

    private void RefreshSelectAll()
    {
        var all = AllSelected;
        var pink = ThemeBrushes.Get(this, "BrandPinkBrush");
        var active = all || _selectAllHovered;
        SelectAllText.Foreground = active ? pink : ThemeBrushes.Get(this, "Text1Brush");
        SelectAllBox.BorderBrush = active ? pink : ThemeBrushes.Get(this, "Text3Brush");
        SelectAllBox.Background = all ? pink : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        SelectAllMark.Opacity = all ? 1 : 0;
    }

    private void OnDownloadClick(object sender, RoutedEventArgs e)
    {
        if (_detail is null || _selected.Count == 0)
        {
            return;
        }
        var cids = _detail.Parts.Where(p => _selected.Contains(p.Cid) && !_cached.Contains(p.Cid)).Select(p => p.Cid).ToList();
        DownloadConfirmed?.Invoke(this, new OfflineCacheSelection(_detail.Bvid, _audioOnly ? null : _qn, _audioOnly, cids));
    }

    private void OnMyDownloadsClick(object sender, RoutedEventArgs e) => MyDownloadsRequested?.Invoke(this, EventArgs.Empty);

    private void OnCloseClick(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
}
