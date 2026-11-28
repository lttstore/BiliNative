using BiliNative.App.Services;
using BiliNative.Network;
using BiliNative.Network.Models;
using Microsoft.UI.Xaml;

namespace BiliNative.App.Player;

/// <summary>
/// The account's actions on the playing video: like, coins, favorite folders, the one-key triple, following the
/// uploader and sending danmaku. Each action asks for a login first and reports the outcome in the player toast;
/// following reports it next to the follow button while that is in view.
/// Coins, favorites and following change the view model only after the server accepted them and ignore repeated
/// triggers while their request is running; a like and a triple show at once and are sent in the background. Used
/// from the UI thread.
/// </summary>
internal sealed class PlayerActions(PlayerViewModel vm, FrameworkElement anchor)
{
    private bool _likeLoginPending;
    private LikeSync? _likeSync;
    private bool _coinBusy;
    private bool _favoriteBusy;
    private bool _followBusy;
    private bool _tripleBusy;
    private bool _danmakuBusy;
    private long _danmakuSentAt = long.MinValue / 2;

    /// <summary>The server's interval between two danmaku of one account (sent with <c>rnd</c>).</summary>
    private const int DanmakuIntervalMilliseconds = 5000;

    /// <summary>
    /// True when an account is logged in. A login made just now first loads the relation, so the action starts
    /// from what the account has already done with the video.
    /// </summary>
    private async Task<bool> EnsureLoginAsync()
    {
        if (AccountService.IsLoggedIn)
        {
            return true;
        }
        if (!await AccountService.RequireLoginAsync(anchor))
        {
            return false;
        }
        await vm.RefreshRelationAsync();
        return true;
    }

    private static bool IsRequestFailure(Exception ex) => ex is BiliApiException or HttpRequestException or TaskCanceledException;

    /// <summary>Shows why a request failed and re-reads the relation, since the server may already be in the requested state.</summary>
    /// <param name="show">Shows the message; the player toast by default.</param>
    private async Task ReportFailureAsync(Exception ex, string fallback, Action<string>? show = null)
    {
        (show ?? vm.ShowToast)(await ApiErrors.FailureMessageAsync(ex, fallback));
        if (ex is BiliApiException)
        {
            _ = vm.RefreshRelationAsync();
        }
    }

    /// <summary>
    /// The like requests of one loaded video. Requests go out one at a time; a toggle made while one is running only
    /// moves <see cref="Target"/>, and sending continues until the server holds the state asked for last.
    /// </summary>
    private sealed class LikeSync(object video, bool confirmed)
    {
        public object Video => video;

        /// <summary>The state the server holds.</summary>
        public bool Confirmed { get; set; } = confirmed;

        /// <summary>The state the user asked for last.</summary>
        public bool Target { get; set; } = !confirmed;

        /// <summary>Completes when no more requests of this sync are running.</summary>
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>
    /// Flips the like at once (state, count and feedback animation) and sends it in the background. A failed request
    /// puts the toolbar back to what the server holds and says why.
    /// </summary>
    public async Task ToggleLikeAsync()
    {
        // A running triple owns the three states until the server has answered.
        if (vm.Detail is not { } detail || _tripleBusy)
        {
            return;
        }
        if (!AccountService.IsLoggedIn)
        {
            if (_likeLoginPending)
            {
                return;
            }
            _likeLoginPending = true;
            try
            {
                if (!await EnsureLoginAsync())
                {
                    return;
                }
            }
            finally
            {
                _likeLoginPending = false;
            }
            // The login loaded the relation: a video the account had liked already stays liked.
            if (!ReferenceEquals(vm.Detail, detail) || vm.IsLiked || _tripleBusy)
            {
                return;
            }
        }

        var like = !vm.IsLiked;
        vm.IsLiked = like;
        vm.LikeCount = Math.Max(0, vm.LikeCount + (like ? 1 : -1));
        if (like)
        {
            vm.RequestToolbarFeedback(PlayerToolbarItem.Like);
        }

        if (_likeSync is { } running && ReferenceEquals(running.Video, detail))
        {
            running.Target = like;
            return;
        }
        var sync = _likeSync = new LikeSync(detail, confirmed: !like);
        Exception? failure = null;
        var failedLike = like;
        try
        {
            while (sync.Target != sync.Confirmed)
            {
                var requested = sync.Target;
                try
                {
                    await App.Bili.Interaction.SetLikeAsync(detail.Aid, requested);
                }
                catch (Exception ex) when (IsRequestFailure(ex))
                {
                    failure = ex;
                    failedLike = requested;
                    break;
                }
                sync.Confirmed = requested;
            }
        }
        finally
        {
            // Released before anything else is awaited, so a toggle made from here on starts its own requests.
            if (_likeSync == sync)
            {
                _likeSync = null;
            }
            sync.Done.TrySetResult();
        }

        if (!ReferenceEquals(vm.Detail, detail))
        {
            return;
        }
        if (failure is null)
        {
            // A relation read during the requests may have shown an older state.
            vm.IsLiked = sync.Confirmed;
            vm.ShowToast(sync.Confirmed ? "点赞成功" : "取消点赞成功");
            return;
        }
        if (vm.IsLiked != sync.Confirmed)
        {
            vm.IsLiked = sync.Confirmed;
            vm.LikeCount = Math.Max(0, vm.LikeCount + (sync.Confirmed ? 1 : -1));
        }
        await ReportFailureAsync(failure, failedLike ? "点赞失败" : "取消点赞失败");
        if (failure is not BiliApiException)
        {
            // Without an answer the server may hold either state.
            _ = vm.RefreshRelationAsync();
        }
    }

    /// <summary>
    /// One-key triple: like, coins and favorite in one request. The three show as done at once, with their feedback
    /// animation; the answer then settles each of them on what the server did, and a failed request puts all three
    /// back. Likes, coins and favorites are held off while the request runs, and a like request already under way
    /// is finished first, so the server never sees them out of order.
    /// </summary>
    public async Task TripleAsync()
    {
        if (vm.Detail is not { } detail || _tripleBusy)
        {
            return;
        }
        var aid = detail.Aid;
        _tripleBusy = true;
        try
        {
            if (!await EnsureLoginAsync() || vm.Detail?.Aid != aid || _coinBusy || _favoriteBusy)
            {
                return;
            }
            var maxCoins = vm.MaxCoins;
            var coinsBefore = vm.CoinsGiven;
            var favoritedBefore = vm.IsFavorited;
            var running = _likeSync is { Video: Services.VideoDetail liking } sync && liking.Aid == aid ? sync : null;
            if (running is null && vm.IsLiked && favoritedBefore && coinsBefore >= maxCoins)
            {
                vm.ShowToast("已经三连过了");
                return;
            }

            _coinBusy = _favoriteBusy = true;
            try
            {
                if (running is not null)
                {
                    running.Target = true;
                }
                // What the server holds; with a like request under way, that request's outcome decides it.
                var likedBefore = vm.IsLiked;
                var coinsShown = Math.Max(coinsBefore, maxCoins);
                SetLiked(true);
                SetCoins(coinsShown, coinsBefore);
                SetFavorited(true);
                vm.RequestTripleFeedback();

                TripleResult result;
                try
                {
                    if (running is not null)
                    {
                        await running.Done.Task;
                        likedBefore = running.Confirmed;
                    }
                    result = await App.Bili.Interaction.TripleAsync(aid);
                }
                catch (Exception ex) when (IsRequestFailure(ex))
                {
                    if (vm.Detail?.Aid == aid)
                    {
                        SetLiked(likedBefore);
                        SetCoins(coinsBefore, coinsShown);
                        SetFavorited(favoritedBefore);
                    }
                    await ReportFailureAsync(ex, "三连失败");
                    if (ex is not BiliApiException)
                    {
                        // Without an answer the server may have done any part of it.
                        _ = vm.RefreshRelationAsync();
                    }
                    return;
                }

                if (vm.Detail?.Aid != aid)
                {
                    return;
                }
                var liked = likedBefore || result.Liked;
                var coins = result.Coined ? Math.Min(maxCoins, coinsBefore + Math.Max(1, result.CoinsGiven)) : coinsBefore;
                var favorited = favoritedBefore || result.Favorited;
                SetLiked(liked);
                SetCoins(coins, coinsShown);
                SetFavorited(favorited);
                vm.ShowToast(TripleMessage(liked, coins > 0, favorited));
                // The relation holds the exact coin count; the coins came out of the account's balance.
                _ = vm.RefreshRelationAsync();
                _ = AccountService.RefreshAsync();
            }
            finally
            {
                _coinBusy = _favoriteBusy = false;
            }
        }
        finally
        {
            _tripleBusy = false;
        }

        void SetLiked(bool liked)
        {
            if (vm.IsLiked != liked)
            {
                vm.IsLiked = liked;
                vm.LikeCount = Math.Max(0, vm.LikeCount + (liked ? 1 : -1));
            }
        }

        void SetCoins(int coins, int shown)
        {
            vm.CoinsGiven = coins;
            vm.CoinCount = Math.Max(0, vm.CoinCount + coins - shown);
        }

        void SetFavorited(bool favorited)
        {
            if (vm.IsFavorited != favorited)
            {
                vm.IsFavorited = favorited;
                vm.FavoriteCount = Math.Max(0, vm.FavoriteCount + (favorited ? 1 : -1));
            }
        }
    }

    private static string TripleMessage(bool liked, bool coined, bool favorited)
    {
        if (liked && coined && favorited)
        {
            return "三连成功";
        }
        (string Name, bool Done)[] parts = [("点赞", liked), ("投币", coined), ("收藏", favorited)];
        var done = string.Join('、', parts.Where(p => p.Done).Select(p => p.Name));
        var failed = string.Join('、', parts.Where(p => !p.Done).Select(p => p.Name));
        return done.Length == 0 ? "三连失败" : $"{done}成功，{failed}失败";
    }

    /// <summary>
    /// Sends <paramref name="draft"/> at the playback position; true when the server accepted it. The toast reports
    /// the outcome, and an accepted danmaku is handed to the danmaku layer to show at once.
    /// </summary>
    public async Task<bool> SendDanmakuAsync(DanmakuDraft draft)
    {
        if (vm.Detail is not { } detail || vm.CurrentCid <= 0 || _danmakuBusy)
        {
            return false;
        }
        var text = draft.Text.Trim();
        if (text.Length == 0)
        {
            vm.ShowToast("弹幕内容不能为空");
            return false;
        }
        if (text.Length > DanmakuDraft.MaxLength)
        {
            vm.ShowToast($"弹幕长度不能超过{DanmakuDraft.MaxLength}个字");
            return false;
        }
        _danmakuBusy = true;
        try
        {
            if (!await EnsureLoginAsync() || vm.Detail?.Aid != detail.Aid)
            {
                return false;
            }
            if (Environment.TickCount64 - _danmakuSentAt < DanmakuIntervalMilliseconds)
            {
                vm.ShowToast("发送频率过快");
                return false;
            }
            var cid = vm.CurrentCid;
            var progress = (int)Math.Clamp(Math.Round(vm.Position * 1000), 0, int.MaxValue);
            PostedDanmaku posted;
            try
            {
                posted = await App.Bili.Danmaku.PostAsync(cid, detail.Aid, text, progress, draft.Color, draft.FontSize, draft.Mode);
            }
            catch (Exception ex) when (IsRequestFailure(ex))
            {
                vm.ShowToast(await ApiErrors.FailureMessageAsync(ex, "弹幕发送失败"));
                return false;
            }
            _danmakuSentAt = Environment.TickCount64;
            vm.NotifyDanmakuSent(cid, new DanmakuItem
            {
                Id = posted.Id,
                ProgressMilliseconds = progress,
                Mode = draft.Mode,
                FontSize = draft.FontSize,
                Color = draft.Color & 0xFFFFFF,
                Content = text,
                PostedAt = DateTimeOffset.Now,
                IsOwn = true,
            });
            vm.ShowToast("发送成功");
            return true;
        }
        finally
        {
            _danmakuBusy = false;
        }
    }

    /// <summary>
    /// Whether the coin dialog may open: logged in, and coins left to give. With none left the toast says so.
    /// </summary>
    public async Task<bool> PrepareCoinAsync()
    {
        if (vm.Detail is null || _coinBusy || !await EnsureLoginAsync() || vm.Detail is null)
        {
            return false;
        }
        if (vm.CoinsGiven >= vm.MaxCoins)
        {
            vm.ShowToast("对本稿件的投币枚数已用完");
            return false;
        }
        return true;
    }

    /// <summary>Gives <paramref name="count"/> coins; true when the server accepted them.</summary>
    public async Task<bool> AddCoinsAsync(int count, bool alsoLike)
    {
        if (vm.Detail is not { } detail || _coinBusy)
        {
            return false;
        }
        _coinBusy = true;
        try
        {
            CoinResult result;
            try
            {
                result = await App.Bili.Interaction.AddCoinsAsync(detail.Aid, count, alsoLike);
            }
            catch (Exception ex) when (IsRequestFailure(ex))
            {
                await ReportFailureAsync(ex, "投币失败");
                return false;
            }
            if (vm.Detail?.Aid == detail.Aid)
            {
                vm.CoinsGiven += count;
                vm.CoinCount += count;
                if (result.Liked && !vm.IsLiked)
                {
                    vm.IsLiked = true;
                    vm.LikeCount++;
                }
                else if (alsoLike && !result.Liked)
                {
                    _ = vm.RefreshRelationAsync();
                }
                vm.RequestToolbarFeedback(PlayerToolbarItem.Coin);
            }
            vm.ShowToast("投币成功，感谢您的支持");
            _ = AccountService.RefreshAsync();
            return true;
        }
        finally
        {
            _coinBusy = false;
        }
    }

    /// <summary>Whether the favorite dialog may open (logged in, details loaded).</summary>
    public async Task<bool> PrepareFavoriteAsync()
        => vm.Detail is not null && !_favoriteBusy && await EnsureLoginAsync() && vm.Detail is not null;

    /// <summary>The account's favorite folders with the state of the current video. Throws when the request fails.</summary>
    public Task<IReadOnlyList<FavoriteFolderState>> LoadFavoriteFoldersAsync(long aid, CancellationToken cancellationToken)
        => App.Bili.Interaction.GetFavoriteFoldersAsync(AccountService.Profile?.Mid ?? 0, aid, cancellationToken);

    /// <summary>Moves the video into and out of folders; true when the server accepted the change.</summary>
    /// <param name="favoritedAfter">The video is in at least one folder once the change applies.</param>
    public async Task<bool> SaveFavoritesAsync(long aid, IReadOnlyCollection<long> add, IReadOnlyCollection<long> remove, bool favoritedAfter)
    {
        if (_favoriteBusy)
        {
            return false;
        }
        _favoriteBusy = true;
        try
        {
            try
            {
                await App.Bili.Interaction.UpdateFavoriteFoldersAsync(aid, add, remove);
            }
            catch (Exception ex) when (IsRequestFailure(ex))
            {
                await ReportFailureAsync(ex, "收藏失败");
                return false;
            }
            var wasFavorited = vm.IsFavorited;
            if (vm.Detail?.Aid == aid)
            {
                vm.IsFavorited = favoritedAfter;
                if (favoritedAfter != wasFavorited)
                {
                    vm.FavoriteCount = Math.Max(0, vm.FavoriteCount + (favoritedAfter ? 1 : -1));
                }
                if (favoritedAfter)
                {
                    vm.RequestToolbarFeedback(PlayerToolbarItem.Favorite);
                }
            }
            vm.ShowToast((wasFavorited, favoritedAfter) switch
            {
                (false, true) => "收藏成功",
                (true, false) => "取消收藏成功",
                _ => "收藏已更新",
            });
            return true;
        }
        finally
        {
            _favoriteBusy = false;
        }
    }

    /// <summary>Follows or unfollows the uploader of the current video.</summary>
    public async Task SetFollowingAsync(bool follow)
    {
        if (vm.Detail is not { } detail || _followBusy)
        {
            return;
        }
        _followBusy = true;
        try
        {
            if (!await EnsureLoginAsync() || vm.Detail?.Aid != detail.Aid || vm.IsFollowing == follow)
            {
                return;
            }
            try
            {
                await App.Bili.Interaction.SetFollowingAsync(detail.Owner.Mid, follow);
            }
            catch (Exception ex) when (IsRequestFailure(ex))
            {
                await ReportFailureAsync(ex, follow ? "关注失败" : "取消关注失败", text => ShowFollowFeedback(detail.Aid, text, isFailure: true));
                return;
            }
            if (vm.Detail?.Aid == detail.Aid)
            {
                vm.IsFollowing = follow;
                vm.OwnerFans = Math.Max(0, vm.OwnerFans + (follow ? 1 : -1));
            }
            ShowFollowFeedback(detail.Aid, follow ? "关注成功" : "已取消关注", isFailure: false);
        }
        finally
        {
            _followBusy = false;
        }
    }

    /// <summary>
    /// The outcome goes next to the follow button while that still shows the uploader it is about; after a switch to
    /// another video, to the toast.
    /// </summary>
    private void ShowFollowFeedback(long aid, string text, bool isFailure)
    {
        if (vm.Detail?.Aid == aid)
        {
            vm.ShowFollowFeedback(text, isFailure);
        }
        else
        {
            vm.ShowToast(text);
        }
    }
}
