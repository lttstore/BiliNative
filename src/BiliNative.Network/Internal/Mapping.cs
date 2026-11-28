using BiliNative.Network.Internal.Json;
using BiliNative.Network.Media;
using BiliNative.Network.Models;

namespace BiliNative.Network.Internal;

internal static class Mapping
{
    public static VideoOwner ToOwner(OwnerDto? owner) =>
        new(owner?.Mid ?? 0, owner?.Name ?? string.Empty, BiliImageUrl.Normalize(owner?.Face));

    public static VideoCardStat ToCardStat(CardStatDto? stat) =>
        new(stat?.View ?? 0, stat?.Danmaku ?? 0, stat?.Like ?? 0);

    public static DateTimeOffset FromUnix(long seconds) =>
        seconds > 0 ? DateTimeOffset.FromUnixTimeSeconds(seconds) : DateTimeOffset.MinValue;
}
