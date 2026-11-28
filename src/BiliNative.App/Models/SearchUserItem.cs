using BiliNative.Network.Models;

namespace BiliNative.App.Models;

/// <summary>
/// A user of the search results as its card shows it. The follow state and the fan count change with the follow
/// button; <see cref="Changed"/> tells the bound card to redraw.
/// </summary>
internal sealed class SearchUserItem(SearchUserResult user)
{
    public SearchUserResult User { get; } = user;

    public long Mid => User.Mid;

    public long Fans { get; private set; } = user.Fans;

    public bool IsFollowing { get; private set; }

    /// <summary>True while a follow request for this user is in flight.</summary>
    public bool IsBusy { get; set; }

    public event Action? Changed;

    /// <summary>Sets the follow state as the server reports it, leaving the fan count alone.</summary>
    public void SetFollowing(bool following)
    {
        if (IsFollowing != following)
        {
            IsFollowing = following;
            Changed?.Invoke();
        }
    }

    /// <summary>Applies a follow or unfollow made here: the fan count moves with it.</summary>
    public void ApplyFollow(bool following)
    {
        if (IsFollowing != following)
        {
            IsFollowing = following;
            Fans = Math.Max(0, Fans + (following ? 1 : -1));
            Changed?.Invoke();
        }
    }

    /// <summary>Redraws the card, e.g. after the logged-in account changed.</summary>
    public void Refresh() => Changed?.Invoke();
}
