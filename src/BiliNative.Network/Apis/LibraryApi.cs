using BiliNative.Network.Internal;
using BiliNative.Network.Internal.Json;
using BiliNative.Network.Media;
using BiliNative.Network.Models;

namespace BiliNative.Network.Apis;

/// <summary>The logged-in account's watch history and favorite folders.</summary>
public sealed class LibraryApi
{
    private const string ArchiveBusiness = "archive";
    private const int VideoResourceType = 2;
    private const int FolderSubscriptionType = 11;
    private const int SeasonSubscriptionType = 21;
    private const int SubscriptionPageSize = 20;
    private const int MaxSubscriptionPages = 50;

    private readonly BiliTransport _transport;

    internal LibraryApi(BiliTransport transport) => _transport = transport;

    /// <summary>
    /// Loads one page of the watch history, newest first; start with a null cursor. Only videos are returned.
    /// Fails with <see cref="BiliErrorCodes.NotLoggedIn"/> when anonymous.
    /// </summary>
    public async Task<HistoryPage> GetHistoryAsync(HistoryCursor? cursor, int pageSize = 20, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        var data = await _transport.GetDataAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.HistoryCursor,
                Query = new QueryParameters()
                    .Add("max", cursor?.Max ?? 0)
                    .Add("view_at", cursor?.ViewAt ?? 0)
                    .Add("business", cursor?.Business)
                    .Add("ps", pageSize)
                    .Add("type", ArchiveBusiness),
            },
            BiliJsonContext.Default.BiliResponseHistoryCursorData,
            cancellationToken).ConfigureAwait(false);

        var next = data.List is { Count: > 0 } && data.Cursor is { } c
            ? new HistoryCursor(c.Max, c.ViewAt, c.Business ?? string.Empty)
            : null;
        return new HistoryPage(ToHistoryItems(data.List), next);
    }

    /// <summary>Searches the watch history by title; <paramref name="page"/> is 1-based.</summary>
    public async Task<HistorySearchPage> SearchHistoryAsync(string keyword, int page, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyword);
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        var data = await _transport.GetDataAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.HistorySearch,
                Query = new QueryParameters().Add("pn", page).Add("keyword", keyword).Add("business", "all"),
            },
            BiliJsonContext.Default.BiliResponseHistorySearchData,
            cancellationToken).ConfigureAwait(false);
        return new HistorySearchPage(ToHistoryItems(data.List), data.HasMore);
    }

    /// <summary>Removes a video from the watch history.</summary>
    public Task DeleteHistoryAsync(long aid, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(aid);
        return _transport.SendAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.HistoryDelete,
                Method = HttpMethod.Post,
                Form = new QueryParameters().Add("kid", $"{ArchiveBusiness}_{aid}"),
                CsrfField = "csrf",
            },
            BiliJsonContext.Default.StatusResponse,
            cancellationToken);
    }

    /// <summary>Lists the favorite folders the account created, default folder first.</summary>
    public async Task<IReadOnlyList<FavoriteFolder>> GetFavoriteFoldersAsync(long mid, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(mid);
        var data = await _transport.GetDataAsync(
            new BiliRequest { Url = BiliEndpoints.FavoriteFolders, Query = new QueryParameters().Add("up_mid", mid) },
            BiliJsonContext.Default.BiliResponseFavoriteFolderListData,
            cancellationToken).ConfigureAwait(false);
        return (data.List ?? []).Select(dto => new FavoriteFolder(dto.Id, dto.Title ?? string.Empty, dto.MediaCount)).ToList();
    }

    /// <summary>
    /// Loads one page (1-based) of a favorite folder, optionally filtered by <paramref name="keyword"/>, newest favorite first.
    /// Only videos are returned.
    /// </summary>
    public async Task<FavoritePage> GetFavoritesAsync(long folderId, int page, string? keyword = null, int pageSize = 20, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(folderId);
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        var data = await _transport.GetDataAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.FavoriteResources,
                Query = new QueryParameters()
                    .Add("media_id", folderId)
                    .Add("pn", page)
                    .Add("ps", pageSize)
                    .Add("keyword", keyword)
                    .Add("order", "mtime")
                    .Add("type", 0)
                    .Add("tid", 0)
                    .Add("platform", "web"),
            },
            BiliJsonContext.Default.BiliResponseFavoriteResourceListData,
            cancellationToken).ConfigureAwait(false);

        var items = new List<FavoriteItem>(data.Medias?.Count ?? 0);
        foreach (var dto in data.Medias ?? [])
        {
            if (dto.Type == VideoResourceType && dto.Id > 0 && !string.IsNullOrEmpty(dto.Bvid))
            {
                items.Add(ToFavoriteItem(dto, dto.Attr != 0));
            }
        }
        return new FavoritePage(items, data.HasMore);
    }

    /// <summary>
    /// Lists every favorite folder and video series the account subscribed to, in the server's order.
    /// Fails with <see cref="BiliErrorCodes.NotLoggedIn"/> when anonymous.
    /// </summary>
    public async Task<IReadOnlyList<FavoriteSubscription>> GetFavoriteSubscriptionsAsync(long mid, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(mid);
        var subscriptions = new List<FavoriteSubscription>();
        for (var page = 1; page <= MaxSubscriptionPages; page++)
        {
            var data = await _transport.GetDataAsync(
                new BiliRequest
                {
                    Url = BiliEndpoints.FavoriteSubscriptions,
                    Query = new QueryParameters()
                        .Add("pn", page)
                        .Add("ps", SubscriptionPageSize)
                        .Add("up_mid", mid)
                        .Add("platform", "web"),
                },
                BiliJsonContext.Default.BiliResponseFavoriteSubscriptionListData,
                cancellationToken).ConfigureAwait(false);

            foreach (var dto in data.List ?? [])
            {
                var kind = dto.Type switch
                {
                    FolderSubscriptionType => FavoriteSubscriptionKind.Folder,
                    SeasonSubscriptionType => FavoriteSubscriptionKind.Season,
                    _ => (FavoriteSubscriptionKind?)null,
                };
                if (kind is { } k && dto.Id > 0)
                {
                    subscriptions.Add(new FavoriteSubscription(
                        k,
                        dto.Id,
                        dto.Title ?? string.Empty,
                        BiliImageUrl.Normalize(dto.Cover),
                        dto.MediaCount,
                        Mapping.ToOwner(dto.Upper),
                        dto.State != 0));
                }
            }
            if (!data.HasMore || data.List is not { Count: > 0 })
            {
                break;
            }
        }
        return subscriptions;
    }

    /// <summary>
    /// Loads one page (1-based) of a subscribed video series in the uploader's order. The server may return the whole
    /// series for any page, so callers stop once a page adds nothing new.
    /// </summary>
    public async Task<FavoriteSeasonPage> GetFavoriteSeasonAsync(long seasonId, int page, int pageSize = 20, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seasonId);
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        var data = await _transport.GetDataAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.FavoriteSeasonResources,
                Query = new QueryParameters().Add("season_id", seasonId).Add("pn", page).Add("ps", pageSize),
            },
            BiliJsonContext.Default.BiliResponseFavoriteSeasonData,
            cancellationToken).ConfigureAwait(false);

        var items = new List<FavoriteItem>(data.Medias?.Count ?? 0);
        foreach (var dto in data.Medias ?? [])
        {
            if (dto.Id > 0 && !string.IsNullOrEmpty(dto.Bvid))
            {
                items.Add(ToFavoriteItem(dto, dto.Attr is 1 or 9));
            }
        }
        return new FavoriteSeasonPage(items, data.Info?.MediaCount ?? 0);
    }

    /// <summary>Unsubscribes from a favorite folder of another user or from a video series.</summary>
    public Task UnsubscribeFavoriteAsync(FavoriteSubscriptionKind kind, long id, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id);
        var season = kind == FavoriteSubscriptionKind.Season;
        return _transport.SendAsync(
            new BiliRequest
            {
                Url = season ? BiliEndpoints.FavoriteSeasonUnsubscribe : BiliEndpoints.FavoriteFolderUnsubscribe,
                Method = HttpMethod.Post,
                Form = new QueryParameters()
                    .Add(season ? "season_id" : "media_id", id)
                    .Add("platform", "web"),
                CsrfField = "csrf",
            },
            BiliJsonContext.Default.StatusResponse,
            cancellationToken);
    }

    private static FavoriteItem ToFavoriteItem(FavoriteMediaDto dto, bool isInvalid) => new(
        dto.Id,
        dto.Bvid ?? string.Empty,
        dto.Ugc?.FirstCid ?? 0,
        dto.Title ?? string.Empty,
        BiliImageUrl.Normalize(dto.Cover),
        dto.Duration,
        Mapping.FromUnix(dto.PubTime),
        Mapping.FromUnix(dto.FavTime),
        Mapping.ToOwner(dto.Upper),
        dto.CntInfo?.Play ?? 0,
        dto.CntInfo?.Danmaku ?? 0,
        isInvalid);

    /// <summary>Removes a video from a favorite folder.</summary>
    public Task RemoveFavoriteAsync(long folderId, long aid, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(folderId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(aid);
        return _transport.SendAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.FavoriteBatchDelete,
                Method = HttpMethod.Post,
                Form = new QueryParameters()
                    .Add("resources", $"{aid}:{VideoResourceType}")
                    .Add("media_id", folderId)
                    .Add("platform", "web"),
                CsrfField = "csrf",
            },
            BiliJsonContext.Default.StatusResponse,
            cancellationToken);
    }

    private static List<HistoryItem> ToHistoryItems(List<HistoryItemDto>? list)
    {
        var items = new List<HistoryItem>(list?.Count ?? 0);
        foreach (var dto in list ?? [])
        {
            if (dto.History is not { Business: ArchiveBusiness, Oid: > 0 } target || string.IsNullOrEmpty(target.Bvid))
            {
                continue;
            }
            items.Add(new HistoryItem(
                target.Oid,
                target.Bvid,
                target.Cid,
                dto.Title ?? string.Empty,
                BiliImageUrl.Normalize(dto.Cover),
                new VideoOwner(dto.AuthorMid, dto.AuthorName ?? string.Empty, string.Empty),
                dto.Duration,
                Mapping.FromUnix(dto.ViewAt),
                dto.Progress));
        }
        return items;
    }
}
