using BiliNative.Network.Internal;
using BiliNative.Network.Internal.Json;
using BiliNative.Network.Models;

namespace BiliNative.Network.Apis;

/// <summary>
/// The logged-in account's actions on a video: like, coins, favorite folders, following the uploader and watch
/// progress. Every call fails with <see cref="BiliErrorCodes.NotLoggedIn"/> when anonymous.
/// </summary>
public sealed class InteractionApi
{
    private const int VideoResourceType = 2;
    private const int FollowAction = 1;
    private const int UnfollowAction = 2;

    private const int FollowingAttribute = 2;
    private const int MutualAttribute = 6;

    private readonly BiliTransport _transport;

    internal InteractionApi(BiliTransport transport) => _transport = transport;

    /// <summary>Whether the account liked, gave coins to or favorited the video, and follows its uploader.</summary>
    public async Task<VideoRelation> GetRelationAsync(long aid, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(aid);
        var data = await _transport.GetDataAsync(
            new BiliRequest { Url = BiliEndpoints.ArchiveRelation, Query = new QueryParameters().Add("aid", aid) },
            BiliJsonContext.Default.BiliResponseArchiveRelationData,
            cancellationToken).ConfigureAwait(false);
        return new VideoRelation(data.Like, data.Coin, data.Favorite, data.Attention);
    }

    /// <summary>Likes the video, or takes the like back when <paramref name="like"/> is false.</summary>
    public Task SetLikeAsync(long aid, bool like, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(aid);
        return _transport.SendAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.ArchiveLike,
                Method = HttpMethod.Post,
                Form = new QueryParameters().Add("aid", aid).Add("like", like ? 1 : 2),
                CsrfField = "csrf",
            },
            BiliJsonContext.Default.StatusResponse,
            cancellationToken);
    }

    /// <summary>
    /// Likes the video, gives it coins and adds it to the default favorite folder in one request
    /// (<c>archive/like/triple</c>). The result tells which of the three took effect.
    /// </summary>
    public async Task<TripleResult> TripleAsync(long aid, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(aid);
        var data = await _transport.GetDataAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.ArchiveTriple,
                Method = HttpMethod.Post,
                Form = new QueryParameters().Add("aid", aid),
                CsrfField = "csrf",
            },
            BiliJsonContext.Default.BiliResponseArchiveTripleData,
            cancellationToken).ConfigureAwait(false);
        return new TripleResult(data.Like, data.Coin, data.Fav, data.Multiply);
    }

    /// <summary>Gives <paramref name="count"/> coins (1 or 2) to the video, optionally liking it as well.</summary>
    public async Task<CoinResult> AddCoinsAsync(long aid, int count, bool alsoLike, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(aid);
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, 2);
        var response = await _transport.SendAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.CoinAdd,
                Method = HttpMethod.Post,
                Form = new QueryParameters()
                    .Add("aid", aid)
                    .Add("multiply", count)
                    .Add("select_like", alsoLike ? 1 : 0)
                    .Add("cross_domain", true),
                CsrfField = "csrf",
            },
            BiliJsonContext.Default.CoinAddResponse,
            cancellationToken).ConfigureAwait(false);
        return new CoinResult(response.Data?.Like ?? false);
    }

    /// <summary>The account's own favorite folders, default folder first, each marked with whether it holds the video.</summary>
    public async Task<IReadOnlyList<FavoriteFolderState>> GetFavoriteFoldersAsync(long mid, long aid, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(mid);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(aid);
        var data = await _transport.GetDataAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.FavoriteFolders,
                Query = new QueryParameters().Add("up_mid", mid).Add("type", VideoResourceType).Add("rid", aid),
                SignWbi = true,
            },
            BiliJsonContext.Default.BiliResponseFavoriteFolderStateListData,
            cancellationToken).ConfigureAwait(false);
        return (data.List ?? [])
            .Select(dto => new FavoriteFolderState(
                dto.Id,
                dto.Title ?? string.Empty,
                dto.MediaCount,
                IsPrivate: (dto.Attr & 1) != 0,
                IsDefault: (dto.Attr & 2) == 0,
                ContainsVideo: dto.FavState == 1))
            .ToList();
    }

    /// <summary>Adds the video to <paramref name="addFolderIds"/> and removes it from <paramref name="removeFolderIds"/> in one request.</summary>
    public Task UpdateFavoriteFoldersAsync(
        long aid,
        IReadOnlyCollection<long> addFolderIds,
        IReadOnlyCollection<long> removeFolderIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(aid);
        return _transport.SendAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.FavoriteDeal,
                Method = HttpMethod.Post,
                Form = new QueryParameters()
                    .Add("rid", aid)
                    .Add("type", VideoResourceType)
                    .Add("add_media_ids", string.Join(',', addFolderIds))
                    .Add("del_media_ids", string.Join(',', removeFolderIds))
                    .Add("platform", "web"),
                CsrfField = "csrf",
                SignWbi = true,
            },
            BiliJsonContext.Default.StatusResponse,
            cancellationToken);
    }

    /// <summary>Follows or unfollows the user <paramref name="mid"/> from the player.</summary>
    public Task SetFollowingAsync(long mid, bool follow, CancellationToken cancellationToken = default)
        => SetFollowingAsync(mid, follow, FollowSource.Player, cancellationToken);

    /// <summary>Follows or unfollows the user <paramref name="mid"/>.</summary>
    public Task SetFollowingAsync(long mid, bool follow, FollowSource source, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(mid);
        return _transport.SendAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.RelationModify,
                Method = HttpMethod.Post,
                Form = new QueryParameters()
                    .Add("fid", mid)
                    .Add("act", follow ? FollowAction : UnfollowAction)
                    .Add("re_src", (int)source),
                CsrfField = "csrf",
                SignWbi = true,
            },
            BiliJsonContext.Default.StatusResponse,
            cancellationToken);
    }

    /// <summary>Returns which of <paramref name="mids"/> the account follows (<c>x/relation/relations</c>).</summary>
    public async Task<IReadOnlySet<long>> GetFollowedAsync(IEnumerable<long> mids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mids);
        var followed = new HashSet<long>();
        var ids = mids.Where(mid => mid > 0).Distinct().ToList();
        if (ids.Count == 0)
        {
            return followed;
        }

        var response = await _transport.SendAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.RelationBatch,
                Query = new QueryParameters().Add("fids", string.Join(',', ids)),
            },
            BiliJsonContext.Default.RelationsResponse,
            cancellationToken).ConfigureAwait(false);
        foreach (var relation in response.Data?.Values ?? Enumerable.Empty<RelationDto>())
        {
            if (relation.Attribute is FollowingAttribute or MutualAttribute)
            {
                followed.Add(relation.Mid);
            }
        }

        return followed;
    }

    /// <summary>Records the watch position of a video part in the account's history.</summary>
    /// <param name="progressSeconds">Playback position in seconds.</param>
    public Task ReportProgressAsync(long aid, long cid, long progressSeconds, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(aid);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cid);
        return _transport.SendAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.HistoryReport,
                Method = HttpMethod.Post,
                Form = new QueryParameters().Add("aid", aid).Add("cid", cid).Add("progress", progressSeconds),
                CsrfField = "csrf",
            },
            BiliJsonContext.Default.StatusResponse,
            cancellationToken);
    }
}
