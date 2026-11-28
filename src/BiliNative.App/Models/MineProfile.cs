namespace BiliNative.App.Models;

/// <summary>Data shown in the user card at the top of the 我的 page.</summary>
public sealed record MineProfile(
    bool IsLoggedIn,
    string Name = "",
    string? AvatarUri = null,
    int Level = 0,
    bool IsVip = false,
    DateTimeOffset? VipExpiresAt = null,
    string BCoin = "-",
    string Coin = "-",
    string Dynamic = "-",
    string Following = "-",
    string Follower = "-")
{
    public static MineProfile LoggedOut { get; } = new(false);

    /// <summary>Logged-in sample used until the account service supplies a profile.</summary>
    public static MineProfile Sample { get; } = new(
        true,
        Name: "示例用户",
        Level: 5,
        BCoin: "0",
        Coin: "128",
        Dynamic: "12",
        Following: "86",
        Follower: "340");
}
