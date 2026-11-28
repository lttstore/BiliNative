namespace BiliNative.Network.Models;

/// <summary>What the logged-in account has done with a video.</summary>
/// <param name="CoinCount">Coins the account has given the video (0, 1 or 2).</param>
/// <param name="IsFollowingOwner">The account follows the uploader.</param>
public sealed record VideoRelation(bool IsLiked, int CoinCount, bool IsFavorited, bool IsFollowingOwner);

/// <summary>Where a follow was made from; sent to the server as <c>re_src</c>.</summary>
public enum FollowSource
{
    /// <summary>The header of a user's space.</summary>
    Space = 11,

    /// <summary>The player's uploader card.</summary>
    Player = 14,

    /// <summary>A user card of the search results.</summary>
    Search = 120,
}

/// <summary>A favorite folder of the account and whether a given video is in it.</summary>
public sealed record FavoriteFolderState(long Id, string Title, int MediaCount, bool IsPrivate, bool IsDefault, bool ContainsVideo);

/// <summary>Result of giving coins to a video.</summary>
/// <param name="Liked">The video was liked together with the coins.</param>
public sealed record CoinResult(bool Liked);

/// <summary>Result of the one-key triple (like, coins and favorite in one request); each part reports whether it took effect.</summary>
/// <param name="CoinsGiven">Coins the request gave; meaningful when <paramref name="Coined"/> is true.</param>
public sealed record TripleResult(bool Liked, bool Coined, bool Favorited, int CoinsGiven);
