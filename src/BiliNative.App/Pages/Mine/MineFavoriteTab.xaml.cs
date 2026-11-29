using BiliNative.App.Controls;
using BiliNative.App.Models;
using BiliNative.App.Services;
using BiliNative.Network;
using BiliNative.Network.Media;
using BiliNative.Network.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace BiliNative.App.Pages.Mine;

/// <summary>
/// 我的收藏 tab: a strip of the account's favorite folders and subscriptions (other users' folders and video series)
/// above the videos of the selected entry.
/// </summary>
public sealed partial class MineFavoriteTab : UserControl, IMineSearchable
{
    private const int PageSize = 20;

    // Covers top out at 344 DIP wide; 672x378 keeps them sharp up to ~200% scaling.
    private const int CoverWidth = 672;
    private const int CoverHeight = 378;

    /// <summary>One entry of the strip; <paramref name="Kind"/> is null for a folder the account created.</summary>
    private sealed record Entry(FavoriteSubscriptionKind? Kind, long Id, string Title, string OwnerName, int MediaCount);

    private readonly List<TextBlock> _labels = [];
    private readonly List<Run?> _suffixes = [];
    private readonly List<Grid> _hosts = [];
    private readonly HashSet<long> _removing = [];
    private Border? _divider;
    private IReadOnlyList<Entry> _entries = [];
    private Entry? _selected;
    private long _entriesMid;
    private int _hover = -1;
    private bool _unsubscribeHover;
    private bool _unsubscribing;
    private string _query = "";

    public MineFavoriteTab()
    {
        InitializeComponent();
        Videos.LogName = "favorite";
        Videos.LoginText = "登录后即可查看我的收藏";
        Videos.MenuItems = item =>
        {
            if (_selected is not { Kind: null } folder)
            {
                return [];
            }
            return [new BiliMenuItem("取消收藏", () => _ = RemoveAsync(item, folder.Id))];
        };
        Videos.PagerFactory = CreatePager;

        UnsubscribeText.PointerEntered += (_, _) => { _unsubscribeHover = true; UpdateLabelColors(); };
        UnsubscribeText.PointerExited += (_, _) => { _unsubscribeHover = false; UpdateLabelColors(); };
        HandCursor.Apply(UnsubscribeText);

        Loaded += (_, _) => AccountService.Changed += OnAccountChanged;
        Unloaded += (_, _) => AccountService.Changed -= OnAccountChanged;
        ThemeBrushes.Track(this, () => UpdateLabelColors());
    }

    public void Search(string query)
    {
        query = query.Trim();
        if (query == _query)
        {
            return;
        }
        _query = query;
        Videos.EmptyText = query.Length > 0 ? "没有找到相关的收藏内容" : null;
        if (IsLoaded)
        {
            Videos.Reload();
        }
    }

    private void OnAccountChanged()
    {
        if (!AccountService.IsLoggedIn)
        {
            _entries = [];
            _entriesMid = 0;
            _selected = null;
            ShowEntries();
        }
    }

    private MineGridPager CreatePager()
    {
        var keyword = _query;
        MineGridPager? inner = null;
        return async cancellationToken =>
        {
            if (inner is null)
            {
                var entry = await ResolveEntryAsync(cancellationToken);
                if (entry is null)
                {
                    return new MineGridPage([], true);
                }
                inner = entry.Kind == FavoriteSubscriptionKind.Season
                    ? CreateSeasonPager(entry.Id, keyword)
                    : CreateFolderPager(entry.Id, keyword);
            }
            return await inner(cancellationToken);
        };
    }

    private static MineGridPager CreateFolderPager(long folderId, string keyword)
    {
        var page = 1;
        return async cancellationToken =>
        {
            var result = await App.Bili.Library.GetFavoritesAsync(folderId, page, keyword, PageSize, cancellationToken);
            page++;
            return new MineGridPage(result.Items.Select(ToCardItem).ToList(), !result.HasMore);
        };
    }

    /// <summary>Requests after which loading a series stops even if the server keeps returning new videos.</summary>
    private const int MaxSeasonPages = 50;

    // A series is shown newest first, so the whole series is loaded before the first page: the endpoint only lists
    // it oldest first. It may also ignore paging and return everything at once, hence the stop on a page that adds
    // nothing new. The endpoint has no search either; the keyword filters the loaded videos by title.
    private static MineGridPager CreateSeasonPager(long seasonId, string keyword)
    {
        List<VideoCardItem>? cards = null;
        var served = 0;
        return async cancellationToken =>
        {
            if (cards is null)
            {
                var items = new List<FavoriteItem>();
                var loaded = new HashSet<long>();
                for (var page = 1; page <= MaxSeasonPages; page++)
                {
                    var result = await App.Bili.Library.GetFavoriteSeasonAsync(seasonId, page, PageSize, cancellationToken);
                    var fresh = result.Items.Where(item => loaded.Add(item.Aid)).ToList();
                    items.AddRange(fresh);
                    if (fresh.Count == 0 || (result.MediaCount > 0 && loaded.Count >= result.MediaCount))
                    {
                        break;
                    }
                }
                // Reversed before the stable sort so videos published in the same second also come newest first.
                items.Reverse();
                cards = items
                    .Where(item => keyword.Length == 0 || item.Title.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(item => item.PublishedAt)
                    .Select(ToCardItem)
                    .ToList();
            }
            var chunk = cards.Skip(served).Take(PageSize).ToList();
            served += chunk.Count;
            return new MineGridPage(chunk, served >= cards.Count);
        };
    }

    /// <summary>Loads the entries when the account changed, then returns the selected one (the first by default); null when there is none.</summary>
    private async Task<Entry?> ResolveEntryAsync(CancellationToken cancellationToken)
    {
        if (AccountService.Profile is not { } profile)
        {
            return null;
        }
        var loaded = _entriesMid != profile.Mid;
        if (loaded)
        {
            // A failing subscription list must not hide the folders the account created.
            var subscriptions = LoadSubscriptionsAsync(profile.Mid, cancellationToken);
            var folders = await App.Bili.Library.GetFavoriteFoldersAsync(profile.Mid, cancellationToken);
            var subscribed = await subscriptions;
            cancellationToken.ThrowIfCancellationRequested();
            _entries =
            [
                .. folders.Select(folder => new Entry(null, folder.Id, folder.Title, string.Empty, folder.MediaCount)),
                .. subscribed.Select(item => new Entry(item.Kind, item.Id, item.Title, item.Owner.Name, item.MediaCount)),
            ];
            _entriesMid = profile.Mid;
            _selected = null;
        }
        if (_selected is null || !_entries.Contains(_selected))
        {
            _selected = _entries.FirstOrDefault();
        }
        if (loaded)
        {
            ShowEntries();
        }
        else
        {
            UpdateLabelColors();
        }
        return _selected;
    }

    private static async Task<IReadOnlyList<FavoriteSubscription>> LoadSubscriptionsAsync(long mid, CancellationToken cancellationToken)
    {
        try
        {
            return await App.Bili.Library.GetFavoriteSubscriptionsAsync(mid, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            AppLog.Write("favorite", $"loading subscriptions failed: {ex.Message}");
            return [];
        }
    }

    private void ShowEntries()
    {
        _labels.Clear();
        _suffixes.Clear();
        _hosts.Clear();
        FolderRow.Children.Clear();
        _divider = null;
        _hover = -1;
        for (var i = 0; i < _entries.Count; i++)
        {
            var index = i;
            var entry = _entries[i];
            if (entry.Kind is not null && _divider is null && i > 0)
            {
                _divider = new Border
                {
                    Width = 1,
                    Height = 14,
                    Margin = new Thickness(6, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                FolderRow.Children.Add(_divider);
            }

            var label = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 14,
            };
            label.Inlines.Add(new Run { Text = entry.Title });
            Run? suffix = null;
            if (entry.Kind == FavoriteSubscriptionKind.Season)
            {
                suffix = new Run { Text = " · 合集", FontSize = 13 };
                label.Inlines.Add(suffix);
            }
            var host = new Grid
            {
                Height = 34,
                Padding = new Thickness(14, 0, 14, 0),
                CornerRadius = new CornerRadius(6),
                Children = { label },
            };
            _hosts.Add(host);
            host.PointerEntered += (_, _) => { _hover = index; UpdateLabelColors(); };
            host.PointerExited += (_, _) => { _hover = -1; UpdateLabelColors(); };
            HandCursor.Apply(host);
            host.Tapped += (_, _) => SelectEntry(index);
            _labels.Add(label);
            _suffixes.Add(suffix);
            FolderRow.Children.Add(host);
        }
        Header.Visibility = _entries.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateLabelColors();
        UpdateInfo();
    }

    private void OnFolderViewChanged(object? sender, ScrollViewerViewChangedEventArgs e) => UpdateScrollArrows();

    private void OnFolderScrollerSizeChanged(object sender, SizeChangedEventArgs e) => UpdateScrollArrows();

    private void OnScrollLeftClick(object sender, RoutedEventArgs e) => ScrollFolders(-1);

    private void OnScrollRightClick(object sender, RoutedEventArgs e) => ScrollFolders(1);

    /// <summary>Scrolls the row by most of its visible width, keeping a little of the previous items in view.</summary>
    private void ScrollFolders(int direction)
        => FolderScroller.ChangeView(FolderScroller.HorizontalOffset + direction * FolderScroller.ViewportWidth * 0.8, null, null);

    private void UpdateScrollArrows()
    {
        var offset = FolderScroller.HorizontalOffset;
        ScrollLeftButton.Visibility = offset > 1 ? Visibility.Visible : Visibility.Collapsed;
        ScrollRightButton.Visibility = offset < FolderScroller.ScrollableWidth - 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnFolderWheel(object sender, PointerRoutedEventArgs e)
    {
        if (FolderScroller.ScrollableWidth <= 0)
        {
            return;
        }
        var delta = e.GetCurrentPoint(FolderScroller).Properties.MouseWheelDelta;
        FolderScroller.ChangeView(FolderScroller.HorizontalOffset - delta, null, null);
        e.Handled = true;
    }

    private void SelectEntry(int index)
    {
        if (_entries[index] == _selected)
        {
            return;
        }
        _selected = _entries[index];
        UpdateLabelColors();
        UpdateInfo();
        Videos.Reload();
    }

    private void UpdateLabelColors()
    {
        var pink = ThemeBrushes.Get(this, "BrandPinkBrush");
        var normal = ThemeBrushes.Get(this, "Text2Brush");
        var secondary = ThemeBrushes.Get(this, "Text3Brush");
        var fill = ThemeBrushes.Get(this, "GraphBgThickBrush");
        var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        for (var i = 0; i < _labels.Count; i++)
        {
            var active = _entries[i] == _selected || i == _hover;
            _labels[i].Foreground = active ? pink : normal;
            _hosts[i].Background = active ? fill : transparent;
            if (_suffixes[i] is { } suffix)
            {
                suffix.Foreground = secondary;
            }
        }
        if (_divider is not null)
        {
            _divider.Background = ThemeBrushes.Get(this, "LineRegularBrush");
        }
        InfoText.Foreground = normal;
        UnsubscribeText.Foreground = _unsubscribeHover ? pink : normal;
    }

    /// <summary>Shows the owner line and the unsubscribe button while a subscription is selected.</summary>
    private void UpdateInfo()
    {
        if (_selected is not { Kind: not null } entry)
        {
            InfoRow.Visibility = Visibility.Collapsed;
            return;
        }
        var count = $"共 {entry.MediaCount} 个视频";
        InfoText.Text = entry.OwnerName.Length > 0 ? $"{entry.OwnerName} · {count}" : count;
        InfoRow.Visibility = Visibility.Visible;
    }

    private async void OnUnsubscribeTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if (_unsubscribing || _selected is not { Kind: { } kind } entry)
        {
            return;
        }
        _unsubscribing = true;
        try
        {
            if (!await BiliDialog.ConfirmAsync(this, "确认取消订阅吗？", "取消订阅"))
            {
                return;
            }
            await App.Bili.Library.UnsubscribeFavoriteAsync(kind, entry.Id);
            _entries = _entries.Where(item => item != entry).ToList();
            if (_selected == entry)
            {
                _selected = _entries.FirstOrDefault();
                Videos.Reload();
            }
            ShowEntries();
            BiliToast.Show(this, "已取消订阅");
        }
        catch (Exception ex) when (ex is BiliApiException or HttpRequestException or TaskCanceledException)
        {
            BiliToast.Show(this, await ApiErrors.FailureMessageAsync(ex, "取消订阅失败，请重试"));
        }
        finally
        {
            _unsubscribing = false;
        }
    }

    private async Task RemoveAsync(VideoCardItem item, long folderId)
    {
        if (folderId == 0 || !_removing.Add(item.Aid))
        {
            return;
        }
        try
        {
            await App.Bili.Library.RemoveFavoriteAsync(folderId, item.Aid);
            if (_selected is { Kind: null } current && current.Id == folderId)
            {
                Videos.RemoveCards(card => card.Aid == item.Aid);
            }
            BiliToast.Show(this, "已取消收藏");
        }
        catch (Exception ex) when (ex is BiliApiException or HttpRequestException or TaskCanceledException)
        {
            BiliToast.Show(this, await ApiErrors.FailureMessageAsync(ex, "取消收藏失败，请重试"));
        }
        finally
        {
            _removing.Remove(item.Aid);
        }
    }

    private static VideoCardItem ToCardItem(FavoriteItem item) => new(
        Bvid: item.Bvid,
        Aid: item.Aid,
        Cid: item.IsInvalid ? 0 : item.Cid,
        Title: item.Title,
        CoverUrl: BiliImageUrl.Resize(item.CoverUrl, CoverWidth, CoverHeight, BiliImageFormat.Jpeg),
        OwnerMid: item.Owner.Mid,
        OwnerName: item.Owner.Name,
        OwnerFace: item.Owner.FaceUrl,
        PlayCount: item.PlayCount,
        DanmakuCount: item.DanmakuCount,
        DurationSeconds: item.DurationSeconds,
        PubDate: item.PublishedAt,
        BadgeText: item.IsInvalid ? "已失效" : null,
        IsUnavailable: item.IsInvalid);
}
