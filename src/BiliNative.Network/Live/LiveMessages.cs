using System.Text.Json;

namespace BiliNative.Network.Live;

/// <summary>
/// A message stream notification. Commands without a typed counterpart arrive as this base type; every message
/// keeps its whole JSON in <see cref="Raw"/>.
/// </summary>
/// <param name="Command"><c>cmd</c> without the <c>:…</c> suffix some commands carry (DANMU_MSG:4:0:2:2:2:0).</param>
public record LiveMessage(string Command, JsonElement Raw);

/// <summary>DANMU_MSG: a danmaku. Anonymous connections receive a masked <paramref name="UserName"/> and uid 0.</summary>
/// <param name="Mode">1 scrolling, 4 bottom, 5 top.</param>
/// <param name="Color">RGB colour.</param>
/// <param name="SentAt">Send time as reported by the server.</param>
/// <param name="EmoticonUrl">Picture of a sticker danmaku (表情弹幕); null for text.</param>
/// <param name="MedalName">Fan medal shown before the name; null when none.</param>
/// <param name="GuardLevel">0 none, 1 总督, 2 提督, 3 舰长.</param>
public sealed record LiveDanmakuMessage(
    JsonElement Raw,
    long Uid,
    string UserName,
    string Text,
    int Mode,
    int FontSize,
    int Color,
    DateTimeOffset SentAt,
    string? EmoticonUrl,
    string? MedalName,
    int MedalLevel,
    int GuardLevel) : LiveMessage("DANMU_MSG", Raw);

/// <summary>
/// SEND_GIFT (JSON) or SEND_GIFT_V2 (the same fields as base64 protobuf): a gift. Anonymous connections receive a
/// masked <paramref name="UserName"/> and uid 0.
/// </summary>
/// <param name="Action">Verb shown before the gift, e.g. 投喂.</param>
/// <param name="CoinType"><c>gold</c> (paid, 电池) or <c>silver</c> (free).</param>
/// <param name="TotalCoin">Value of the whole batch in the coin type (1000 gold = 1 CNY).</param>
public sealed record LiveGiftMessage(
    JsonElement Raw,
    string Command,
    long Uid,
    string UserName,
    long GiftId,
    string GiftName,
    int Count,
    string Action,
    string CoinType,
    long TotalCoin) : LiveMessage(Command, Raw);

/// <summary>Kind of an <see cref="LiveInteractMessage"/>.</summary>
public enum LiveInteractKind
{
    Unknown = 0,
    Enter = 1,
    Follow = 2,
    Share = 3,
    SpecialFollow = 4,
    MutualFollow = 5,
}

/// <summary>INTERACT_WORD / INTERACT_WORD_V2: a viewer entered, followed or shared the room.</summary>
public sealed record LiveInteractMessage(JsonElement Raw, string Command, long Uid, string UserName, LiveInteractKind Kind, DateTimeOffset? At)
    : LiveMessage(Command, Raw);

/// <summary>SUPER_CHAT_MESSAGE: a paid pinned message (醒目留言); its sender is not masked for anonymous connections.</summary>
/// <param name="Price">Price in CNY.</param>
/// <param name="DurationSeconds">How long it stays pinned.</param>
/// <param name="BackgroundColor">Colour of the card as the server writes it (#RRGGBB).</param>
public sealed record LiveSuperChatMessage(
    JsonElement Raw,
    long Id,
    long Uid,
    string UserName,
    string Text,
    int Price,
    int DurationSeconds,
    DateTimeOffset StartTime,
    string BackgroundColor) : LiveMessage("SUPER_CHAT_MESSAGE", Raw);

/// <summary>GUARD_BUY: a viewer bought or renewed 舰长 / 提督 / 总督.</summary>
/// <param name="GuardLevel">1 总督, 2 提督, 3 舰长.</param>
/// <param name="Count">Months bought.</param>
/// <param name="Price">Price in gold coins (1000 = 1 CNY).</param>
public sealed record LiveGuardBuyMessage(JsonElement Raw, long Uid, string UserName, int GuardLevel, int Count, long Price)
    : LiveMessage("GUARD_BUY", Raw);

/// <summary>ONLINE_RANK_COUNT: size of the high-energy (高能) list, shown as the room's viewer figure.</summary>
/// <param name="OnlineCount">Online viewer figure when the server sends it; null otherwise.</param>
public sealed record LiveOnlineCountMessage(JsonElement Raw, long Count, long? OnlineCount) : LiveMessage("ONLINE_RANK_COUNT", Raw);

/// <summary>WATCHED_CHANGE: how many people watched this broadcast (N人看过).</summary>
public sealed record LiveWatchedMessage(JsonElement Raw, long Count, string Text) : LiveMessage("WATCHED_CHANGE", Raw);

/// <summary>LIKE_INFO_V3_UPDATE: total likes of this broadcast.</summary>
public sealed record LiveLikeCountMessage(JsonElement Raw, long Count) : LiveMessage("LIKE_INFO_V3_UPDATE", Raw);

/// <summary>LIVE / PREPARING: the broadcast started or ended.</summary>
public sealed record LiveStatusChangeMessage(JsonElement Raw, string Command, bool IsLive) : LiveMessage(Command, Raw);

/// <summary>ROOM_CHANGE: the title or area changed.</summary>
public sealed record LiveRoomChangeMessage(JsonElement Raw, string Title, string AreaName, string ParentAreaName) : LiveMessage("ROOM_CHANGE", Raw);

/// <summary>WARNING / CUT_OFF: the platform warned the anchor or cut the broadcast.</summary>
public sealed record LiveModerationMessage(JsonElement Raw, string Command, string Text) : LiveMessage(Command, Raw);
