using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using BiliNative.Network.Internal;
using BiliNative.Network.Internal.Json;
using BiliNative.Network.Media;
using BiliNative.Network.Models;
using BiliNative.Network.Signing;

namespace BiliNative.Network.Apis;

/// <summary>
/// Dynamics (动态) of the web client: the following feed, the uploaders and live rooms above it, a user's space feed
/// and liking a dynamic. The following feed and the portal need a login and fail with
/// <see cref="BiliErrorCodes.NotLoggedIn"/> when anonymous.
/// </summary>
public sealed partial class DynamicApi
{
    // The feature set the web client sends; it switches pictures to the opus form and old draws into opus majors.
    private const string FeedFeatures = "itemOpusStyle,listOnlyfans,opusBigCover,onlyfansVote,decorationCard,onlyfansAssetsV2,forwardListHidden,ugcDelete";
    private const string SpaceFeatures = "itemOpusStyle,listOnlyfans,opusBigCover,onlyfansVote,forwardListHidden,decorationCard,commentsNewVersion,onlyfansAssetsV2,ugcDelete,onlyfansQaCard";
    private const string TimezoneOffset = "-480";

    private readonly BiliTransport _transport;

    internal DynamicApi(BiliTransport transport) => _transport = transport;

    /// <summary>
    /// Fetches a page of the following feed. Pass the <see cref="DynamicFeedPage.Offset"/> of the previous page for the
    /// next one; <paramref name="hostMid"/> limits the feed to one followed uploader.
    /// </summary>
    public Task<DynamicFeedPage> GetFeedAsync(
        DynamicFeedType type,
        string? offset = null,
        long hostMid = 0,
        CancellationToken cancellationToken = default)
    {
        var query = new QueryParameters()
            .Add("timezone_offset", TimezoneOffset)
            .Add("type", type == DynamicFeedType.Video ? "video" : "all")
            .Add("platform", "web");
        if (!string.IsNullOrEmpty(offset))
        {
            query.Add("offset", offset);
        }
        if (hostMid > 0)
        {
            query.Add("host_mid", hostMid);
        }
        query.Add("features", FeedFeatures).Add("web_location", WebLocations.DynamicPage);
        return GetPageAsync(new BiliRequest { Url = BiliEndpoints.DynamicFeedAll, Query = query, SignWbi = true }, cancellationToken);
    }

    /// <summary>
    /// Fetches a page of the dynamics a user published (their space), pinned dynamic first. Pass the
    /// <see cref="DynamicFeedPage.Offset"/> of the previous page for the next one. Anonymous requests carry the WBI
    /// signature and dm_img fingerprint of the web client, yet the server sometimes answers them with an empty page
    /// (code 0, no items, no further page); logged-in requests are answered in full.
    /// </summary>
    public Task<DynamicFeedPage> GetSpaceFeedAsync(long mid, string? offset = null, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(mid);
        var query = new QueryParameters()
            .Add("offset", offset ?? string.Empty)
            .Add("host_mid", mid)
            .Add("timezone_offset", TimezoneOffset)
            .Add("platform", "web")
            .Add("features", SpaceFeatures)
            .Add("web_location", WebLocations.SpaceDynamic);
        return GetPageAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.DynamicFeedSpace,
                Query = query,
                SignWbi = true,
                ConfigureQuery = static (parameters, session) =>
                {
                    if (session.IsAuthenticated)
                    {
                        parameters.Add("dm_img_switch", 0);
                    }
                    else
                    {
                        DmImgParameters.Append(parameters, session.RequiredIdentity.WebGlRenderer);
                    }
                },
            },
            cancellationToken);
    }

    /// <summary>Followed uploaders, those with unseen dynamics marked, and the followed rooms that are live.</summary>
    public async Task<DynamicPortal> GetPortalAsync(CancellationToken cancellationToken = default)
    {
        var data = await _transport.GetDataAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.DynamicPortal,
                Query = new QueryParameters().Add("up_list_more", 1).Add("web_location", WebLocations.DynamicPage),
            },
            BiliJsonContext.Default.BiliResponseDynamicPortalData,
            cancellationToken).ConfigureAwait(false);

        var ups = (data.UpList?.Items ?? [])
            .Where(up => up.Mid > 0)
            .Select(up => new DynamicUpdatedUp(up.Mid, up.Uname ?? string.Empty, BiliImageUrl.Normalize(up.Face), up.HasUpdate))
            .ToList();
        var live = new List<DynamicLiveUser>();
        foreach (var user in data.LiveUsers?.Items ?? [])
        {
            var roomId = ParseLong(user.RoomId);
            if (roomId <= 0)
            {
                continue;
            }
            live.Add(new DynamicLiveUser(
                ParseLong(user.Mid),
                user.Uname ?? string.Empty,
                BiliImageUrl.Normalize(user.Face),
                user.Title ?? string.Empty,
                roomId,
                NormalizeUrl(user.JumpUrl) ?? $"https://live.bilibili.com/{roomId}"));
        }
        return new DynamicPortal(ups, live, Math.Max(data.LiveUsers?.Count ?? 0, live.Count));
    }

    /// <summary>Likes the dynamic, or takes the like back when <paramref name="like"/> is false.</summary>
    public Task SetLikeAsync(string dynamicId, bool like, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(dynamicId);
        var body = new DynamicThumbBody { DynamicId = dynamicId, Up = like ? 1 : 2 };
        return _transport.SendAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.DynamicThumb,
                Method = HttpMethod.Post,
                JsonBody = JsonSerializer.Serialize(body, BiliJsonContext.Default.DynamicThumbBody),
                ConfigureQuery = static (parameters, session) => parameters.Add("csrf", session.CsrfToken ?? string.Empty),
            },
            BiliJsonContext.Default.StatusResponse,
            cancellationToken);
    }

    private async Task<DynamicFeedPage> GetPageAsync(BiliRequest request, CancellationToken cancellationToken)
    {
        var data = await _transport.GetDataAsync(request, BiliJsonContext.Default.BiliResponseDynamicFeedData, cancellationToken)
            .ConfigureAwait(false);
        var items = (data.Items ?? []).Select(item => ToItem(item, isOriginal: false)).ToList();
        var offset = string.IsNullOrEmpty(data.Offset) ? null : data.Offset;
        return new DynamicFeedPage(items, offset, data.HasMore && offset is not null, data.UpdateBaseline);
    }

    #region Mapping

    private static DynamicItem ToItem(DynamicItemDto dto, bool isOriginal)
    {
        var modules = dto.Modules;
        var body = modules?.Dynamic;
        var major = body?.Major;
        var kind = ToKind(dto.Type);
        var id = dto.IdStr ?? string.Empty;

        var content = ToContent(major);
        if (kind == DynamicKind.Unavailable && content is not DynamicUnavailableContent)
        {
            content = new DynamicUnavailableContent("源动态已被作者删除");
        }
        else if (content is DynamicUnavailableContent)
        {
            kind = DynamicKind.Unavailable;
        }

        var opus = major?.Opus;
        var text = ToRichText(body?.Desc) ?? ToRichText(opus?.Summary);
        var url = NormalizeUrl(opus?.JumpUrl) ?? NormalizeUrl(dto.Basic?.JumpUrl)
            ?? (id.Length > 0 ? $"https://www.bilibili.com/opus/{id}" : null);

        return new DynamicItem
        {
            Id = id,
            Kind = kind,
            TypeName = dto.Type ?? string.Empty,
            Author = ToAuthor(modules?.Author),
            Title = string.IsNullOrWhiteSpace(opus?.Title) ? null : opus.Title,
            Text = text,
            Content = content,
            Attachment = ToAttachment(body?.Additional),
            Topic = string.IsNullOrWhiteSpace(body?.Topic?.Name) ? null : new DynamicTopic(body.Topic.Name, NormalizeUrl(body.Topic.JumpUrl)),
            Original = !isOriginal && dto.Orig is { } orig ? ToItem(orig, isOriginal: true) : null,
            Stat = ToStat(modules?.Stat),
            Url = url,
            IsPinned = modules?.Author?.IsTop ?? false,
        };
    }

    private static DynamicKind ToKind(string? type) => type switch
    {
        "DYNAMIC_TYPE_FORWARD" => DynamicKind.Forward,
        "DYNAMIC_TYPE_AV" => DynamicKind.Video,
        "DYNAMIC_TYPE_DRAW" => DynamicKind.Draw,
        "DYNAMIC_TYPE_WORD" => DynamicKind.Word,
        "DYNAMIC_TYPE_ARTICLE" => DynamicKind.Article,
        "DYNAMIC_TYPE_LIVE_RCMD" or "DYNAMIC_TYPE_LIVE" => DynamicKind.Live,
        "DYNAMIC_TYPE_PGC" or "DYNAMIC_TYPE_PGC_UNION" => DynamicKind.Pgc,
        "DYNAMIC_TYPE_UGC_SEASON" => DynamicKind.UgcSeason,
        "DYNAMIC_TYPE_COURSES" or "DYNAMIC_TYPE_COURSES_SEASON" or "DYNAMIC_TYPE_COURSES_BATCH" => DynamicKind.Courses,
        "DYNAMIC_TYPE_MUSIC" => DynamicKind.Music,
        "DYNAMIC_TYPE_NONE" => DynamicKind.Unavailable,
        _ => DynamicKind.Other,
    };

    private static DynamicAuthor ToAuthor(DynamicAuthorDto? author)
    {
        var time = author?.PubTime ?? string.Empty;
        var action = author?.PubAction ?? string.Empty;
        var publish = time.Length > 0 && action.Length > 0 ? $"{time} · {action}" : time + action;
        var color = author?.Vip is { Status: 1, NicknameColor.Length: > 0 } vip ? vip.NicknameColor : null;
        return new DynamicAuthor(
            author?.Mid ?? 0,
            author?.Name ?? string.Empty,
            BiliImageUrl.Normalize(author?.Face),
            publish,
            Mapping.FromUnix(ParseLong(author?.PubTs)),
            color);
    }

    private static DynamicStat ToStat(DynamicStatDto? stat) => stat is null
        ? DynamicStat.Empty
        : new DynamicStat(stat.Forward?.Count ?? 0, stat.Comment?.Count ?? 0, stat.Like?.Count ?? 0, stat.Like?.Status ?? false);

    private static DynamicContent? ToContent(DynamicMajorDto? major)
    {
        switch (major?.Type)
        {
            case null:
                return null;
            case "MAJOR_TYPE_ARCHIVE" when major.Archive is { } archive:
                return ToVideo(archive);
            case "MAJOR_TYPE_UGC_SEASON" when major.UgcSeason is { } season:
                return ToVideo(season);
            case "MAJOR_TYPE_OPUS":
                return ToPictures(major.Opus?.Pics);
            case "MAJOR_TYPE_DRAW":
                return ToPictures(major.Draw?.Items);
            case "MAJOR_TYPE_ARTICLE" when major.Article is { } article:
                return new DynamicLinkContent(
                    article.Title ?? string.Empty,
                    article.Desc ?? string.Empty,
                    BiliImageUrl.Normalize(article.Covers?.FirstOrDefault()),
                    NullIfEmpty(article.Label),
                    NormalizeUrl(article.JumpUrl) ?? (article.Id > 0 ? $"https://www.bilibili.com/read/cv{article.Id}" : null));
            case "MAJOR_TYPE_LIVE_RCMD":
                return ToLive(major.LiveRcmd);
            case "MAJOR_TYPE_LIVE" when major.Live is { Id: > 0 } live:
                return new DynamicLiveContent(
                    live.Id,
                    live.Title ?? string.Empty,
                    BiliImageUrl.Normalize(live.Cover),
                    live.DescFirst ?? string.Empty,
                    live.DescSecond ?? string.Empty,
                    live.LiveState == 1,
                    NormalizeUrl(live.JumpUrl) ?? $"https://live.bilibili.com/{live.Id}");
            case "MAJOR_TYPE_PGC" when major.Pgc is { } pgc:
                return new DynamicPgcContent(
                    pgc.SeasonId,
                    pgc.EpId,
                    pgc.Title ?? string.Empty,
                    BiliImageUrl.Normalize(pgc.Cover),
                    NullIfEmpty(pgc.Badge?.Text),
                    pgc.Stat?.Play ?? string.Empty,
                    pgc.Stat?.Danmaku ?? string.Empty,
                    NormalizeUrl(pgc.JumpUrl) ?? (pgc.EpId > 0 ? $"https://www.bilibili.com/bangumi/play/ep{pgc.EpId}" : null));
            case "MAJOR_TYPE_COURSES" when major.Courses is { } courses:
                return ToLink(courses, courses.SubTitle ?? courses.Desc);
            case "MAJOR_TYPE_COMMON" when major.Common is { } common:
                return ToLink(common, common.Desc);
            case "MAJOR_TYPE_MUSIC" when major.Music is { } music:
                return ToLink(music, music.Label);
            case "MAJOR_TYPE_MEDIALIST" when major.Medialist is { } medialist:
                return ToLink(medialist, medialist.SubTitle);
            case "MAJOR_TYPE_UPOWER_COMMON" when major.UpowerCommon is { } upower:
                return ToLink(upower, upower.Desc);
            case "MAJOR_TYPE_NONE":
                return new DynamicUnavailableContent(NullIfEmpty(major.None?.Tips) ?? "源动态已被作者删除");
            case "MAJOR_TYPE_BLOCKED":
                return new DynamicUnavailableContent(NullIfEmpty(major.Blocked?.HintMessage) ?? "该动态暂时无法查看");
            default:
                return null;
        }
    }

    private static DynamicVideoContent? ToVideo(DynamicArchiveDto archive)
    {
        var bvid = NullIfEmpty(archive.Bvid) ?? FindBvid(archive.JumpUrl);
        if (bvid is null)
        {
            return null;
        }
        return new DynamicVideoContent(
            bvid,
            ParseLong(archive.Aid),
            archive.Title ?? string.Empty,
            BiliImageUrl.Normalize(archive.Cover),
            archive.DurationText ?? string.Empty,
            archive.Stat?.Play ?? string.Empty,
            archive.Stat?.Danmaku ?? string.Empty,
            NullIfEmpty(archive.Badge?.Text),
            NormalizeUrl(archive.JumpUrl));
    }

    private static DynamicPicturesContent? ToPictures(List<DynamicPictureDto>? pictures)
    {
        var list = ToPictureList(pictures);
        return list.Count == 0 ? null : new DynamicPicturesContent(list);
    }

    private static List<DynamicPicture> ToPictureList(List<DynamicPictureDto>? pictures) => (pictures ?? [])
        .Select(picture => (Url: BiliImageUrl.Normalize(picture.Url ?? picture.Src), picture.Width, picture.Height))
        .Where(picture => picture.Url.Length > 0)
        .Select(picture => new DynamicPicture(picture.Url, (int)picture.Width, (int)picture.Height))
        .ToList();

    private static DynamicLiveContent? ToLive(DynamicLiveRcmdDto? rcmd)
    {
        if (string.IsNullOrEmpty(rcmd?.Content))
        {
            return null;
        }
        DynamicLivePlayInfoDto? info;
        try
        {
            info = JsonSerializer.Deserialize(rcmd.Content, BiliJsonContext.Default.DynamicLiveContentDto)?.LivePlayInfo;
        }
        catch (JsonException)
        {
            return null;
        }
        if (info is not { RoomId: > 0 })
        {
            return null;
        }
        return new DynamicLiveContent(
            info.RoomId,
            info.Title ?? string.Empty,
            BiliImageUrl.Normalize(info.Cover),
            info.AreaName ?? string.Empty,
            info.WatchedShow?.TextLarge ?? string.Empty,
            info.LiveStatus == 1,
            NormalizeUrl(info.Link) ?? $"https://live.bilibili.com/{info.RoomId}");
    }

    private static DynamicLinkContent ToLink(DynamicCommonDto card, string? description) => new(
        card.Title ?? string.Empty,
        description ?? string.Empty,
        BiliImageUrl.Normalize(card.Cover),
        NullIfEmpty(card.Badge?.Text) ?? NullIfEmpty(card.Label),
        NormalizeUrl(card.JumpUrl));

    private static DynamicRichText? ToRichText(DynamicDescDto? desc)
    {
        if (desc is null)
        {
            return null;
        }
        var nodes = (desc.RichTextNodes ?? []).Select(ToNode).Where(node => node.Text.Length > 0 || node.Kind == DynamicTextNodeKind.Emoji).ToList();
        var plain = desc.Text ?? string.Concat(nodes.Select(node => node.Text));
        if (nodes.Count == 0 && plain.Length > 0)
        {
            nodes.Add(new DynamicTextNode(DynamicTextNodeKind.Text, plain));
        }
        return nodes.Count == 0 ? null : new DynamicRichText(plain, nodes, desc.HasMore);
    }

    private static DynamicTextNode ToNode(DynamicRichNodeDto node)
    {
        var text = node.Text ?? node.OrigText ?? string.Empty;
        var url = NormalizeUrl(node.JumpUrl);
        return node.Type switch
        {
            "RICH_TEXT_NODE_TYPE_TEXT" => new DynamicTextNode(DynamicTextNodeKind.Text, text),
            "RICH_TEXT_NODE_TYPE_AT" => new DynamicTextNode(DynamicTextNodeKind.Mention, text, url, node.Rid),
            "RICH_TEXT_NODE_TYPE_TOPIC" => new DynamicTextNode(DynamicTextNodeKind.Topic, text, url),
            "RICH_TEXT_NODE_TYPE_EMOJI" => new DynamicTextNode(
                DynamicTextNodeKind.Emoji,
                node.Emoji?.Text ?? text,
                EmojiUrl: NullIfEmpty(BiliImageUrl.Normalize(node.Emoji?.IconUrl)) ?? NullIfEmpty(BiliImageUrl.Normalize(node.Emoji?.WebpUrl)),
                IsLargeEmoji: node.Emoji?.Size == 2),
            "RICH_TEXT_NODE_TYPE_WEB" => new DynamicTextNode(DynamicTextNodeKind.Link, text, url),
            "RICH_TEXT_NODE_TYPE_BV" or "RICH_TEXT_NODE_TYPE_AV" => new DynamicTextNode(
                DynamicTextNodeKind.Video,
                text,
                url,
                FindBvid(node.Rid) ?? FindBvid(node.JumpUrl) ?? FindBvid(text)),
            "RICH_TEXT_NODE_TYPE_CV" => new DynamicTextNode(DynamicTextNodeKind.Article, text, url, node.Rid),
            "RICH_TEXT_NODE_TYPE_LOTTERY" => new DynamicTextNode(DynamicTextNodeKind.Lottery, text, url, node.Rid),
            "RICH_TEXT_NODE_TYPE_VOTE" => new DynamicTextNode(DynamicTextNodeKind.Vote, text, url, node.Rid),
            "RICH_TEXT_NODE_TYPE_GOODS" => new DynamicTextNode(DynamicTextNodeKind.Goods, text, url),
            "RICH_TEXT_NODE_TYPE_VIEW_PICTURE" => new DynamicTextNode(DynamicTextNodeKind.Pictures, text, url, Pictures: ToPictureList(node.Pics)),
            _ => new DynamicTextNode(url is null ? DynamicTextNodeKind.Text : DynamicTextNodeKind.Other, text, url),
        };
    }

    private static DynamicAttachment? ToAttachment(DynamicAdditionalDto? additional)
    {
        switch (additional?.Type)
        {
            case "ADDITIONAL_TYPE_RESERVE" when additional.Reserve is { } reserve:
                var lines = new[] { reserve.Desc1?.Text, reserve.Desc2?.Text }.Where(line => !string.IsNullOrEmpty(line));
                return new DynamicAttachment(
                    DynamicAttachmentKind.Reserve,
                    string.Empty,
                    reserve.Title ?? string.Empty,
                    string.Join("  ", lines),
                    string.Empty,
                    NormalizeUrl(reserve.JumpUrl));
            case "ADDITIONAL_TYPE_GOODS" when additional.Goods?.Items?.FirstOrDefault() is { } goods:
                return new DynamicAttachment(
                    DynamicAttachmentKind.Goods,
                    additional.Goods.HeadText ?? string.Empty,
                    goods.Name ?? string.Empty,
                    NullIfEmpty(goods.Price) ?? goods.Brief ?? string.Empty,
                    BiliImageUrl.Normalize(goods.Cover),
                    NormalizeUrl(goods.JumpUrl));
            case "ADDITIONAL_TYPE_VOTE" when additional.Vote is { } vote:
                return new DynamicAttachment(
                    DynamicAttachmentKind.Vote,
                    string.Empty,
                    vote.Desc ?? string.Empty,
                    string.Create(CultureInfo.InvariantCulture, $"{vote.JoinNum}人参与"),
                    string.Empty,
                    null);
            case "ADDITIONAL_TYPE_COMMON" when additional.Common is { } common:
                var desc = new[] { common.Desc1, common.Desc2 }.Where(line => !string.IsNullOrEmpty(line));
                return new DynamicAttachment(
                    DynamicAttachmentKind.Game,
                    common.HeadText ?? string.Empty,
                    common.Title ?? string.Empty,
                    string.Join("  ", desc),
                    BiliImageUrl.Normalize(common.Cover),
                    NormalizeUrl(common.JumpUrl));
            case "ADDITIONAL_TYPE_UGC" when additional.Ugc is { } ugc:
                return new DynamicAttachment(
                    DynamicAttachmentKind.Video,
                    ugc.HeadText ?? string.Empty,
                    ugc.Title ?? string.Empty,
                    string.Join("  ", new[] { ugc.Duration, ugc.DescSecond }.Where(line => !string.IsNullOrEmpty(line))),
                    BiliImageUrl.Normalize(ugc.Cover),
                    NormalizeUrl(ugc.JumpUrl),
                    FindBvid(ugc.JumpUrl));
            default:
                return null;
        }
    }

    /// <summary>https form of a web link; null for empty values and app-only schemes.</summary>
    private static string? NormalizeUrl(string? url)
    {
        var normalized = BiliImageUrl.Normalize(url);
        return Uri.TryCreate(normalized, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? normalized
            : null;
    }

    private static string? FindBvid(string? text) =>
        string.IsNullOrEmpty(text) ? null : BvidPattern().Match(text) is { Success: true } match ? match.Value : null;

    private static long ParseLong(string? value) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? result : 0;

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    [GeneratedRegex("BV[0-9A-Za-z]{10}")]
    private static partial Regex BvidPattern();

    #endregion
}
