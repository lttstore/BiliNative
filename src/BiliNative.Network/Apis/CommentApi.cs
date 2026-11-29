using BiliNative.Network.Internal;
using BiliNative.Network.Internal.Json;
using BiliNative.Network.Media;
using BiliNative.Network.Models;

namespace BiliNative.Network.Apis;

/// <summary>
/// Comment lists and the logged-in account's actions on comments. The actions fail with
/// <see cref="BiliErrorCodes.NotLoggedIn"/> when anonymous.
/// </summary>
public sealed class CommentApi
{
    /// <summary>Comment area type of a video (archive).</summary>
    private const int ArchiveType = 1;

    private const string WebLocation = "1315875";
    private const string MainUrl = BiliEndpoints.Api + "/x/v2/reply/wbi/main";
    private const string ReplyUrl = BiliEndpoints.Api + "/x/v2/reply/reply";
    private const string DialogUrl = BiliEndpoints.Api + "/x/v2/reply/dialog/cursor";
    private const string EmotePanelUrl = BiliEndpoints.Api + "/x/emote/user/panel/web";
    private const string LikeUrl = BiliEndpoints.Api + "/x/v2/reply/action";
    private const string DislikeUrl = BiliEndpoints.Api + "/x/v2/reply/hate";
    private const string AddUrl = BiliEndpoints.Api + "/x/v2/reply/add";
    private const int ReplyPageSize = 10;
    private const int DialogPageSize = 20;

    /// <summary>Package type of text emoticons.</summary>
    private const int TextEmoteType = 4;

    /// <summary><c>plat</c> of a comment sent from the web client.</summary>
    private const int WebPlatform = 1;

    /// <summary>Label of a comment liked by the uploader when the response carries no label of its own.</summary>
    private const string UpLikedLabel = "UP主觉得很赞";

    private readonly BiliTransport _transport;

    internal CommentApi(BiliTransport transport) => _transport = transport;

    /// <summary>
    /// One page of the comments of a video (<c>wbi/main</c>), including the first reply previews of each comment.
    /// </summary>
    /// <param name="aid">Numeric video id (the comment area's <c>oid</c>).</param>
    /// <param name="offset">
    /// <see cref="CommentListPage.NextOffset"/> of the previous page; null or empty for the first page.
    /// </param>
    public async Task<CommentListPage> GetVideoCommentsAsync(
        long aid,
        CommentOrder order = CommentOrder.Hot,
        string? offset = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(aid);

        var query = new QueryParameters()
            .Add("oid", aid)
            .Add("type", ArchiveType)
            .Add("mode", order == CommentOrder.Newest ? 2 : 3)
            .Add("pagination_str", BuildPagination(offset))
            .Add("plat", 1)
            .Add("web_location", WebLocation);

        var data = await _transport.GetDataAsync(
            new BiliRequest { Url = MainUrl, Query = query, SignWbi = true },
            BiliJsonContext.Default.BiliResponseCommentMainData,
            cancellationToken).ConfigureAwait(false);

        var cursor = data.Cursor!;
        var isEnd = cursor.IsEnd;
        var next = cursor.PaginationReply?.NextOffset;
        return new CommentListPage
        {
            TotalCount = cursor.AllCount,
            Items = (data.Replies ?? []).Select(ToComment).ToList(),
            NextOffset = isEnd || string.IsNullOrEmpty(next) ? null : next,
            IsEnd = isEnd,
        };
    }

    /// <summary>One page (10 items) of the replies under a top-level comment.</summary>
    /// <param name="aid">Numeric video id (the comment area's <c>oid</c>).</param>
    /// <param name="rootId">Id of the top-level comment.</param>
    /// <param name="page">1-based page number.</param>
    public async Task<CommentReplyPage> GetRepliesAsync(
        long aid,
        long rootId,
        int page = 1,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(aid);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rootId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(page);

        var query = new QueryParameters()
            .Add("oid", aid)
            .Add("type", ArchiveType)
            .Add("root", rootId)
            .Add("pn", page)
            .Add("ps", ReplyPageSize);

        var data = await _transport.GetDataAsync(
            new BiliRequest { Url = ReplyUrl, Query = query },
            BiliJsonContext.Default.BiliResponseCommentReplyData,
            cancellationToken).ConfigureAwait(false);

        var total = data.Page!.Count;
        return new CommentReplyPage
        {
            TotalCount = total,
            Items = (data.Replies ?? []).Select(ToComment).ToList(),
            HasMore = page * ReplyPageSize < total,
        };
    }

    /// <summary>
    /// One page of the conversation a reply belongs to: the chain of replies answering one another, oldest first.
    /// </summary>
    /// <param name="aid">Numeric video id (the comment area's <c>oid</c>).</param>
    /// <param name="rootId">Id of the top-level comment.</param>
    /// <param name="dialogId"><see cref="Comment.DialogId"/> of a reply in the conversation.</param>
    /// <param name="minFloor"><see cref="CommentDialogPage.NextMinFloor"/> of the previous page; null for the first.</param>
    public async Task<CommentDialogPage> GetDialogAsync(
        long aid,
        long rootId,
        long dialogId,
        long? minFloor = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(aid);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rootId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dialogId);

        var query = new QueryParameters()
            .Add("oid", aid)
            .Add("type", ArchiveType)
            .Add("root", rootId)
            .Add("dialog", dialogId)
            .Add("size", DialogPageSize);
        if (minFloor is { } floor)
        {
            query.Add("min_floor", floor);
        }

        var data = await _transport.GetDataAsync(
            new BiliRequest { Url = DialogUrl, Query = query },
            BiliJsonContext.Default.BiliResponseCommentDialogData,
            cancellationToken).ConfigureAwait(false);

        var items = (data.Replies ?? []).Select(ToComment).ToList();
        var reached = data.Cursor?.MaxFloor ?? 0;
        var last = data.Dialog?.MaxFloor ?? 0;
        return new CommentDialogPage
        {
            Items = items,
            NextMinFloor = items.Count > 0 && reached > 0 && reached < last ? reached + 1 : null,
        };
    }

    /// <summary>
    /// The emote packages of the comment box: those of the account, or the free ones when anonymous.
    /// </summary>
    public async Task<IReadOnlyList<EmotePackage>> GetEmotePackagesAsync(CancellationToken cancellationToken = default)
    {
        var data = await _transport.GetDataAsync(
            new BiliRequest { Url = EmotePanelUrl, Query = new QueryParameters().Add("business", "reply") },
            BiliJsonContext.Default.BiliResponseEmotePanelData,
            cancellationToken).ConfigureAwait(false);

        return (data.Packages ?? [])
            .Select(package =>
            {
                var isText = package.Type == TextEmoteType;
                var emotes = (package.Emote ?? [])
                    .Where(e => !string.IsNullOrEmpty(e.Text) && (isText || !string.IsNullOrEmpty(e.Url)))
                    .Select(e => new Emote(e.Text!, isText ? string.Empty : BiliImageUrl.Normalize(e.Url), e.Flags?.NoAccess == true))
                    .ToList();
                return new EmotePackage(
                    package.Id,
                    package.Text ?? string.Empty,
                    BiliImageUrl.Normalize(package.Url),
                    isText,
                    package.Meta?.Size == 2,
                    emotes);
            })
            .Where(package => package.Emotes.Count > 0)
            .ToList();
    }

    /// <summary>Likes the comment, or takes the like back. Liking also clears the account's dislike.</summary>
    /// <param name="aid">Numeric video id (the comment area's <c>oid</c>).</param>
    public Task SetLikeAsync(long aid, long commentId, bool like, CancellationToken cancellationToken = default)
        => SetAttitudeAsync(LikeUrl, aid, commentId, like, cancellationToken);

    /// <summary>Dislikes the comment, or takes the dislike back. Disliking also clears the account's like.</summary>
    /// <param name="aid">Numeric video id (the comment area's <c>oid</c>).</param>
    public Task SetDislikeAsync(long aid, long commentId, bool dislike, CancellationToken cancellationToken = default)
        => SetAttitudeAsync(DislikeUrl, aid, commentId, dislike, cancellationToken);

    private Task SetAttitudeAsync(string url, long aid, long commentId, bool on, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(aid);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(commentId);
        return _transport.SendAsync(
            new BiliRequest
            {
                Url = url,
                Method = HttpMethod.Post,
                Form = new QueryParameters()
                    .Add("type", ArchiveType)
                    .Add("oid", aid)
                    .Add("rpid", commentId)
                    .Add("action", on ? 1 : 0),
                CsrfField = "csrf",
            },
            BiliJsonContext.Default.StatusResponse,
            cancellationToken);
    }

    /// <summary>Publishes a comment on a video, or a reply when <paramref name="rootId"/> is given.</summary>
    /// <param name="aid">Numeric video id (the comment area's <c>oid</c>).</param>
    /// <param name="rootId">Id of the top-level comment the reply belongs to; 0 for a top-level comment.</param>
    /// <param name="parentId">
    /// Id of the comment being answered: <paramref name="rootId"/> for a direct reply, the answered reply otherwise.
    /// </param>
    public async Task<PostedComment> AddAsync(
        long aid,
        string message,
        long rootId = 0,
        long parentId = 0,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(aid);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        ArgumentOutOfRangeException.ThrowIfNegative(rootId);
        ArgumentOutOfRangeException.ThrowIfNegative(parentId);

        var form = new QueryParameters()
            .Add("type", ArchiveType)
            .Add("oid", aid)
            .Add("message", message)
            .Add("plat", WebPlatform);
        if (rootId != 0)
        {
            form.Add("root", rootId).Add("parent", parentId != 0 ? parentId : rootId);
        }

        var data = await _transport.GetDataAsync(
            new BiliRequest { Url = AddUrl, Method = HttpMethod.Post, Form = form, CsrfField = "csrf" },
            BiliJsonContext.Default.BiliResponseCommentAddData,
            cancellationToken).ConfigureAwait(false);
        return new PostedComment(data.Rpid, data.Reply is { } reply ? ToComment(reply) : null);
    }

    private static string BuildPagination(string? offset) =>
        "{\"offset\":\"" + System.Text.Json.JsonEncodedText.Encode(offset ?? string.Empty) + "\"}";

    private static Comment ToComment(CommentDto item)
    {
        var member = item.Member;
        var emotes = (item.Content?.Emote ?? [])
            .Where(e => !string.IsNullOrEmpty(e.Value.Url))
            .Select(e => new CommentEmote(e.Key, BiliImageUrl.Normalize(e.Value.Url), e.Value.Meta?.Size == 2))
            .ToList();

        var labels = (item.CardLabel ?? [])
            .Select(l => l.Text)
            .Where(t => !string.IsNullOrEmpty(t))
            .Select(t => t!)
            .ToList();
        if (labels.Count == 0 && item.UpAction?.Like == true)
        {
            labels.Add(UpLikedLabel);
        }

        return new Comment
        {
            Id = item.Rpid,
            User = new CommentUser(
                member?.Mid ?? 0,
                member?.Name ?? string.Empty,
                BiliImageUrl.Normalize(member?.Avatar),
                member?.LevelInfo?.CurrentLevel ?? 0,
                member?.Vip?.VipStatus == 1)
            {
                NameColor = string.IsNullOrEmpty(member?.Vip?.NicknameColor) ? null : member.Vip.NicknameColor,
                IsSenior = member?.IsSeniorMember == 1,
            },
            Message = item.Content?.Message ?? string.Empty,
            Emotes = emotes,
            LikeCount = item.Like,
            Attitude = item.Action switch
            {
                1 => CommentAttitude.Liked,
                2 => CommentAttitude.Disliked,
                _ => CommentAttitude.None,
            },
            PostedAt = Mapping.FromUnix(item.Ctime),
            ReplyCount = item.ReplyCount,
            Replies = (item.Replies ?? []).Select(ToComment).ToList(),
            ReplyEntryText = string.IsNullOrEmpty(item.ReplyControl?.SubReplyEntryText) ? null : item.ReplyControl.SubReplyEntryText,
            Location = string.IsNullOrWhiteSpace(item.ReplyControl?.Location) ? null : item.ReplyControl.Location.Trim(),
            Pictures = (item.Content?.Pictures ?? [])
                .Where(p => !string.IsNullOrEmpty(p.Src))
                .Select(p => new CommentPicture(BiliImageUrl.Normalize(p.Src), (int)p.Width, (int)p.Height))
                .ToList(),
            Labels = labels,
            RootId = item.Root,
            ParentId = item.Parent,
            DialogId = item.Dialog,
        };
    }
}
