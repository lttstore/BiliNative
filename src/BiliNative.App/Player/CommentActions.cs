using BiliNative.App.Services;
using BiliNative.Network;
using BiliNative.Network.Media;
using BiliNative.Network.Models;
using Microsoft.UI.Xaml;

namespace BiliNative.App.Player;

/// <summary>
/// The account's actions on the comments of the playing video: like, dislike and publishing. Each action asks for a
/// login first. Like and dislike show at once and are taken back when the server refuses; failures are reported in
/// the player toast. Used from the UI thread.
/// </summary>
internal sealed class CommentActions(PlayerViewModel vm, FrameworkElement anchor)
{
    private const int FaceSize = 80;

    /// <summary>Comments with a like or dislike request running.</summary>
    private readonly HashSet<long> _busy = [];
    private bool _posting;

    /// <summary>
    /// True when an account is logged in, asking for a login when there is none. A login made just now also loads
    /// what the account has done with the video.
    /// </summary>
    public async Task<bool> EnsureLoginAsync()
    {
        if (AccountService.IsLoggedIn)
        {
            return true;
        }
        if (!await AccountService.RequireLoginAsync(anchor))
        {
            return false;
        }
        _ = vm.RefreshRelationAsync();
        return true;
    }

    private static bool IsRequestFailure(Exception ex) => ex is BiliApiException or HttpRequestException or TaskCanceledException;

    public Task ToggleLikeAsync(VideoComment comment)
        => SetAttitudeAsync(comment, comment.Attitude == CommentAttitude.Liked ? CommentAttitude.None : CommentAttitude.Liked, dislikeRequest: false);

    public Task ToggleDislikeAsync(VideoComment comment)
        => SetAttitudeAsync(comment, comment.Attitude == CommentAttitude.Disliked ? CommentAttitude.None : CommentAttitude.Disliked, dislikeRequest: true);

    /// <param name="dislikeRequest">
    /// The change goes through the dislike endpoint rather than the like one. Either endpoint clears the opposite
    /// attitude on the server when it sets its own.
    /// </param>
    private async Task SetAttitudeAsync(VideoComment comment, CommentAttitude target, bool dislikeRequest)
    {
        if (vm.Detail is not { } detail || !_busy.Add(comment.Id))
        {
            return;
        }
        try
        {
            if (!await EnsureLoginAsync() || vm.Detail?.Aid != detail.Aid)
            {
                return;
            }

            var (attitude, like) = (comment.Attitude, comment.Like);
            Apply(comment, target, like + LikeDelta(attitude, target));
            try
            {
                if (dislikeRequest)
                {
                    await App.Bili.Comments.SetDislikeAsync(detail.Aid, comment.Id, target == CommentAttitude.Disliked);
                }
                else
                {
                    await App.Bili.Comments.SetLikeAsync(detail.Aid, comment.Id, target == CommentAttitude.Liked);
                }
            }
            catch (Exception ex) when (IsRequestFailure(ex))
            {
                Apply(comment, attitude, like);
                vm.ShowToast(await ApiErrors.FailureMessageAsync(ex, "操作失败，请稍后重试"));
            }
        }
        finally
        {
            _busy.Remove(comment.Id);
        }
    }

    private static int LikeDelta(CommentAttitude from, CommentAttitude to)
        => (to == CommentAttitude.Liked ? 1 : 0) - (from == CommentAttitude.Liked ? 1 : 0);

    private static void Apply(VideoComment comment, CommentAttitude attitude, long like)
    {
        comment.Attitude = attitude;
        comment.Like = Math.Max(0, like);
        comment.NotifyChanged();
    }

    /// <summary>
    /// Publishes <paramref name="text"/> as a comment on the video, or as a reply under <paramref name="root"/>.
    /// A reply that answers another reply (<paramref name="replyTo"/>) is sent with the "回复 @name :" prefix.
    /// </summary>
    /// <returns>The published comment, already counted; null when nothing was published.</returns>
    public async Task<VideoComment?> PostAsync(string text, VideoComment? root = null, VideoComment? replyTo = null)
    {
        if (vm.Detail is not { } detail || _posting)
        {
            return null;
        }
        _posting = true;
        try
        {
            if (!await EnsureLoginAsync() || vm.Detail?.Aid != detail.Aid)
            {
                return null;
            }

            var toReply = root is not null && replyTo is not null && replyTo.Id != root.Id;
            var message = toReply ? $"回复 @{replyTo!.UserName} :{text}" : text;
            PostedComment posted;
            try
            {
                posted = await App.Bili.Comments.AddAsync(detail.Aid, message, root?.Id ?? 0, toReply ? replyTo!.Id : root?.Id ?? 0);
            }
            catch (Exception ex) when (IsRequestFailure(ex))
            {
                vm.ShowToast(await ApiErrors.FailureMessageAsync(ex, "发送失败，请稍后重试"));
                return null;
            }

            var comment = posted.Comment is { } stored
                ? LivePlayerDetailSource.ToComment(stored)
                : OwnComment(posted.Id, message, toReply);
            if (vm.Detail?.Aid == detail.Aid)
            {
                if (root is null)
                {
                    vm.AddPostedComment(comment);
                }
                else
                {
                    vm.CountPostedReply();
                    root.ReplyCount++;
                    root.ReplyEntryText = null;
                    root.NotifyChanged();
                }
            }
            vm.ShowToast("发送成功");
            return comment;
        }
        finally
        {
            _posting = false;
        }
    }

    /// <summary>The comment as it will read, for a response that carries only its id.</summary>
    private static VideoComment OwnComment(long id, string message, bool isReplyToReply)
    {
        var profile = AccountService.Profile;
        return new VideoComment(
            Id: id,
            UserName: profile?.Name ?? string.Empty,
            Face: BiliImageUrl.Resize(profile?.FaceUrl, FaceSize, FaceSize, BiliImageFormat.Jpeg),
            Content: message,
            Emotes: [],
            Time: DateTimeOffset.Now,
            Like: 0,
            ReplyCount: 0,
            Replies: [])
        {
            Level = profile?.Level ?? 0,
            IsReplyToReply = isReplyToReply,
        };
    }
}
