using System.Globalization;
using BiliNative.App.Controls;
using BiliNative.App.Navigation;
using BiliNative.App.Pages.Space;
using BiliNative.App.Services;
using BiliNative.Network;
using BiliNative.Network.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace BiliNative.App.Pages;

/// <summary>
/// A user's space: the profile header with the counters and the follow button, a sticky tab row and the selected
/// tab's content. The navigation parameter is the user's mid.
/// </summary>
/// <remarks>
/// The header merges the profile (<c>acc/info</c>) with the user card, the relation counts and the upload totals,
/// which load together; the user card stands in for the profile when risk control refuses it. Each tab is a
/// <see cref="SpaceTab"/>: listing one in <see cref="Tabs"/> adds it to the tab row.
/// </remarks>
public sealed partial class SpacePage : Page
{
    /// <summary>relation/modify answer for following a user the account already follows.</summary>
    private const int AlreadyFollowingCode = 22014;

    private static readonly SpaceTab[] Tabs =
    [
        new("投稿", context => new SpaceVideoTab(context)),
        new("动态", context => new SpaceDynamicTab(context)),
    ];

    private readonly FrameworkElement?[] _tabContents = new FrameworkElement?[Tabs.Length];
    private SpaceTabContext? _context;
    private CancellationTokenSource? _headerCts;
    private CancellationTokenSource? _relationCts;
    private int _selectedTab = -1;
    private bool _following;
    private bool _followBusy;

    /// <summary>The header shows a profile that can be followed (loaded, not deleted).</summary>
    private bool _followable;

    public SpacePage()
    {
        InitializeComponent();
        NavTabs.SetItems(Tabs.Select(tab => tab.Title));
        NavTabs.SelectionChanged += (_, index) => SelectTab(index);
        Header.FollowRequested += () => _ = ToggleFollowAsync();
        Header.RetryRequested += () => _ = LoadHeaderAsync();

        ThemeBrushes.Track(this, () => SkeletonShimmer.UpdateTheme(this));
        Loaded += (_, _) =>
        {
            AccountService.Changed += OnAccountChanged;
            SkeletonShimmer.UpdateTheme(this);
            UpdateFollowButton();
        };
        Unloaded += (_, _) =>
        {
            AccountService.Changed -= OnAccountChanged;
            _headerCts?.Cancel();
            _relationCts?.Cancel();
        };
    }

    /// <summary>The user whose space is shown.</summary>
    public long Mid { get; private set; }

    private bool IsSelf => AccountService.Profile?.Mid == Mid;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        Mid = ((e.Parameter as NavigationArgs)?.Parameter ?? e.Parameter) switch
        {
            long value => value,
            int value => value,
            string text when long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) => value,
            _ => 0,
        };
        if (Mid <= 0)
        {
            ShowSpaceState("该用户不存在", keepHeader: false);
            return;
        }

        _context = new SpaceTabContext(Mid, Scroller, ScrollToContentTop);
        SelectTab(0);
        _ = LoadHeaderAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _headerCts?.Cancel();
        _relationCts?.Cancel();
    }

    #region Tabs

    private void SelectTab(int index)
    {
        if (index == _selectedTab || _context is null)
        {
            return;
        }
        _selectedTab = index;
        NavTabs.SelectedIndex = index;
        TabHost.Content = _tabContents[index] ??= Tabs[index].CreateContent(_context);
        ScrollToContentTop();
    }

    /// <summary>Scroll offset at which the tab row starts to stick.</summary>
    private double StickyOffset => Wrapper.RowDefinitions[0].ActualHeight + Nav.Margin.Top;

    private void ScrollToContentTop()
    {
        if (Scroller.VerticalOffset > StickyOffset)
        {
            Scroller.ChangeView(null, StickyOffset, null, true);
        }
    }

    /// <summary>Keeps the tab row pinned to the top of the scroll area once the header has scrolled away.</summary>
    private void OnScrollViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
        => NavShift.Y = Math.Max(0, Scroller.VerticalOffset - StickyOffset);

    /// <summary>Replaces the tabs with a message about the whole space; the header stays when it has a profile to show.</summary>
    private void ShowSpaceState(string text, bool keepHeader)
    {
        Header.Visibility = keepHeader ? Visibility.Visible : Visibility.Collapsed;
        Nav.Visibility = Visibility.Collapsed;
        TabHost.Visibility = Visibility.Collapsed;
        TabHost.Content = null;
        SpacePlaceholder.Text = text;
        SpacePlaceholder.Visibility = Visibility.Visible;
    }

    #endregion

    #region Header

    private async Task LoadHeaderAsync()
    {
        _headerCts?.Cancel();
        var cts = _headerCts = new CancellationTokenSource();
        var mid = Mid;
        Header.ShowLoading();
        SkeletonShimmer.Start();

        var profileTask = Capture(App.Bili.Space.GetProfileAsync(mid, cts.Token));
        var cardTask = Capture(App.Bili.Space.GetUserCardAsync(mid, cts.Token));
        var relationTask = Capture(App.Bili.Space.GetRelationStatAsync(mid, cts.Token));
        var upStatTask = Capture(App.Bili.Space.GetUpStatAsync(mid, cts.Token));
        await Task.WhenAll(profileTask, cardTask, relationTask, upStatTask);
        if (cts.IsCancellationRequested)
        {
            return;
        }

        var (profile, profileError) = profileTask.Result;
        var (card, cardError) = cardTask.Result;
        var (relation, _) = relationTask.Result;
        var (upStat, _) = upStatTask.Result;

        if (IsNotFound(profileError) && (card is null || IsNotFound(cardError)))
        {
            ShowSpaceState("该用户不存在", keepHeader: false);
            return;
        }

        var shown = profile ?? card?.Profile;
        if (shown is null)
        {
            AppLog.Write("space", $"loading the profile failed: {profileError?.Message}; card: {cardError?.Message}");
            Header.ShowFailed();
            BiliToast.Show(this, await SpaceErrors.MessageAsync(profileError ?? cardError!, "UP主信息加载失败，请重试"));
            return;
        }
        if (profile is not null && card is not null)
        {
            shown = shown with { IsFollowed = profile.IsFollowed || card.Profile.IsFollowed };
        }

        Header.Show(new SpaceHeaderInfo(
            shown,
            relation?.Following ?? card?.Following,
            relation?.Follower ?? card?.Follower,
            upStat?.Likes ?? card?.Likes,
            upStat?.VideoViews));
        _followable = !shown.IsDeleted;
        if (!_followBusy)
        {
            _following = AccountService.IsLoggedIn && shown.IsFollowed;
        }
        UpdateFollowButton();

        if (shown.IsDeleted)
        {
            ShowSpaceState("该账号已注销", keepHeader: true);
        }
    }

    private static bool IsNotFound(Exception? error) => error is BiliApiException { Code: BiliErrorCodes.NotFound };

    private static async Task<(T? Value, Exception? Error)> Capture<T>(Task<T> task)
    {
        try
        {
            return (await task, null);
        }
        catch (Exception ex) when (ex is BiliApiException or HttpRequestException or OperationCanceledException)
        {
            return (default, ex);
        }
    }

    #endregion

    #region Follow

    private void UpdateFollowButton()
        => Header.SetFollow(_followable && !IsSelf, _following);

    /// <summary>Re-reads the follow state after a login or logout; the own space has no follow button.</summary>
    private async void OnAccountChanged()
    {
        _relationCts?.Cancel();
        if (!AccountService.IsLoggedIn || IsSelf)
        {
            _following = false;
            UpdateFollowButton();
            return;
        }
        UpdateFollowButton();

        var cts = _relationCts = new CancellationTokenSource();
        try
        {
            var followed = await App.Bili.Interaction.GetFollowedAsync([Mid], cts.Token);
            if (!cts.IsCancellationRequested && !_followBusy)
            {
                _following = followed.Contains(Mid);
                UpdateFollowButton();
            }
        }
        catch (Exception ex) when (ex is BiliApiException or HttpRequestException or OperationCanceledException)
        {
            if (!cts.IsCancellationRequested)
            {
                AppLog.Write("space", $"loading the follow state failed: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Follows or unfollows the user after a login. The button and the follower count change at once and return to
    /// their previous state when the request fails.
    /// </summary>
    private async Task ToggleFollowAsync()
    {
        if (_followBusy)
        {
            return;
        }
        _followBusy = true;
        try
        {
            if (!await AccountService.RequireLoginAsync(this) || IsSelf)
            {
                return;
            }
            var follow = !_following;
            ApplyFollow(follow);
            try
            {
                await App.Bili.Interaction.SetFollowingAsync(Mid, follow, FollowSource.Space);
                BiliToast.Show(this, follow ? "关注成功" : "已取消关注");
            }
            catch (BiliApiException ex) when (follow && ex.Code == AlreadyFollowingCode)
            {
                // Already followed (the state was not known, e.g. right after the login): only the count is undone.
                Header.AdjustFollowers(-1);
            }
            catch (Exception ex) when (ex is BiliApiException or HttpRequestException or TaskCanceledException)
            {
                AppLog.Write("space", $"{(follow ? "follow" : "unfollow")} failed: {ex.Message}");
                ApplyFollow(!follow);
                BiliToast.Show(this, await SpaceErrors.MessageAsync(ex, follow ? "关注失败，请重试" : "取消关注失败，请重试"));
            }
        }
        finally
        {
            _followBusy = false;
        }
    }

    private void ApplyFollow(bool following)
    {
        if (_following == following)
        {
            return;
        }
        _following = following;
        Header.AdjustFollowers(following ? 1 : -1);
        UpdateFollowButton();
    }

    #endregion
}
