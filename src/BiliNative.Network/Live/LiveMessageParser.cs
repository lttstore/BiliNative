using System.Globalization;
using System.Text.Json;
using BiliNative.Network.Internal;

namespace BiliNative.Network.Live;

/// <summary>Turns the JSON body of a <see cref="LiveOperation.Message"/> packet into a <see cref="LiveMessage"/>.</summary>
public static class LiveMessageParser
{
    /// <exception cref="JsonException">The body is not JSON.</exception>
    /// <exception cref="FormatException">The body has no <c>cmd</c>.</exception>
    public static LiveMessage Parse(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json);
        var root = JsonElement.ParseValue(ref reader);
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("cmd", out var cmdElement) || cmdElement.GetString() is not { Length: > 0 } cmd)
        {
            throw new FormatException("Message without cmd.");
        }

        var colon = cmd.IndexOf(':');
        var command = colon > 0 ? cmd[..colon] : cmd;
        var data = root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object ? d : default;
        return command switch
        {
            "DANMU_MSG" => ParseDanmaku(root),
            "SEND_GIFT" when data.ValueKind == JsonValueKind.Object => new LiveGiftMessage(
                root,
                command,
                Long(data, "uid"),
                Str(data, "uname"),
                Long(data, "giftId"),
                Str(data, "giftName"),
                (int)Long(data, "num"),
                Str(data, "action"),
                Str(data, "coin_type"),
                Long(data, "total_coin")),
            "INTERACT_WORD" when data.ValueKind == JsonValueKind.Object => new LiveInteractMessage(
                root,
                command,
                Long(data, "uid"),
                Str(data, "uname"),
                ToInteractKind(Long(data, "msg_type")),
                FromUnixSeconds(Long(data, "timestamp"))),
            "INTERACT_WORD_V2" when data.ValueKind == JsonValueKind.Object => ParseInteractV2(root, Str(data, "pb")),
            "SEND_GIFT_V2" when data.ValueKind == JsonValueKind.Object => ParseGiftV2(root, Str(data, "pb")),
            "SUPER_CHAT_MESSAGE" when data.ValueKind == JsonValueKind.Object => new LiveSuperChatMessage(
                root,
                Long(data, "id"),
                Long(data, "uid"),
                data.TryGetProperty("user_info", out var user) ? Str(user, "uname") : string.Empty,
                Str(data, "message"),
                (int)Long(data, "price"),
                (int)Long(data, "time"),
                FromUnixSeconds(Long(data, "start_time")) ?? DateTimeOffset.MinValue,
                Str(data, "background_bottom_color")),
            "GUARD_BUY" when data.ValueKind == JsonValueKind.Object => new LiveGuardBuyMessage(
                root,
                Long(data, "uid"),
                Str(data, "username"),
                (int)Long(data, "guard_level"),
                (int)Long(data, "num"),
                Long(data, "price")),
            "ONLINE_RANK_COUNT" when data.ValueKind == JsonValueKind.Object => new LiveOnlineCountMessage(
                root,
                Long(data, "count"),
                data.TryGetProperty("online_count", out _) ? Long(data, "online_count") : null),
            "WATCHED_CHANGE" when data.ValueKind == JsonValueKind.Object => new LiveWatchedMessage(root, Long(data, "num"), Str(data, "text_large")),
            "LIKE_INFO_V3_UPDATE" when data.ValueKind == JsonValueKind.Object => new LiveLikeCountMessage(root, Long(data, "click_count")),
            "LIVE" => new LiveStatusChangeMessage(root, command, IsLive: true),
            "PREPARING" => new LiveStatusChangeMessage(root, command, IsLive: false),
            "ROOM_CHANGE" when data.ValueKind == JsonValueKind.Object => new LiveRoomChangeMessage(
                root,
                Str(data, "title"),
                Str(data, "area_name"),
                Str(data, "parent_area_name")),
            "WARNING" or "CUT_OFF" => new LiveModerationMessage(root, command, Str(root, "msg")),
            _ => new LiveMessage(command, root),
        };
    }

    // info[0]: [_, mode, font size, colour, send time (ms), …, 13: sticker, …]; info[1]: text;
    // info[2]: [uid, name, …]; info[3]: medal [level, name, …] or []; info[7]: guard level.
    private static LiveDanmakuMessage ParseDanmaku(JsonElement root)
    {
        var info = root.GetProperty("info");
        var meta = info[0];
        var user = info[2];
        var medal = info.GetArrayLength() > 3 && info[3].ValueKind == JsonValueKind.Array && info[3].GetArrayLength() >= 2 ? info[3] : default;
        string? emoticon = null;
        if (meta.GetArrayLength() > 13 && meta[13].ValueKind == JsonValueKind.Object && meta[13].TryGetProperty("url", out var url))
        {
            emoticon = url.GetString();
        }

        return new LiveDanmakuMessage(
            root,
            Uid: AsLong(user[0]),
            UserName: user.GetArrayLength() > 1 ? user[1].GetString() ?? string.Empty : string.Empty,
            Text: info[1].GetString() ?? string.Empty,
            Mode: (int)AsLong(meta[1]),
            FontSize: (int)AsLong(meta[2]),
            Color: (int)AsLong(meta[3]),
            SentAt: DateTimeOffset.FromUnixTimeMilliseconds(AsLong(meta[4])),
            EmoticonUrl: string.IsNullOrEmpty(emoticon) ? null : emoticon,
            MedalName: medal.ValueKind == JsonValueKind.Array ? medal[1].GetString() : null,
            MedalLevel: medal.ValueKind == JsonValueKind.Array ? (int)AsLong(medal[0]) : 0,
            GuardLevel: info.GetArrayLength() > 7 ? (int)AsLong(info[7]) : 0);
    }

    // INTERACT_WORD_V2 carries the INTERACT_WORD fields as base64 protobuf: 1 uid, 2 uname, 5 msg_type, 7 timestamp.
    private static LiveMessage ParseInteractV2(JsonElement root, string pb)
    {
        var bytes = Convert.FromBase64String(pb);
        var reader = new ProtobufReader(bytes);
        long uid = 0, kind = 0, timestamp = 0;
        var name = string.Empty;
        while (!reader.IsEnd)
        {
            var (field, type) = reader.ReadTag();
            switch (field)
            {
                case 1 when type == WireType.Varint:
                    uid = reader.ReadInt64();
                    break;
                case 2 when type == WireType.LengthDelimited:
                    name = reader.ReadString();
                    break;
                case 5 when type == WireType.Varint:
                    kind = reader.ReadInt64();
                    break;
                case 7 when type == WireType.Varint:
                    timestamp = reader.ReadInt64();
                    break;
                default:
                    reader.Skip(type);
                    break;
            }
        }
        return new LiveInteractMessage(root, "INTERACT_WORD_V2", uid, name, ToInteractKind(kind), FromUnixSeconds(timestamp));
    }

    // SEND_GIFT_V2: 1 uid, 2 uname, 10 gift { 1 id, 2 name, 3 num, 7 total coin, 8 coin type, 18 action }.
    private static LiveMessage ParseGiftV2(JsonElement root, string pb)
    {
        var reader = new ProtobufReader(Convert.FromBase64String(pb));
        long uid = 0, giftId = 0, count = 0, total = 0;
        string name = string.Empty, giftName = string.Empty, coinType = string.Empty, action = string.Empty;
        while (!reader.IsEnd)
        {
            var (field, type) = reader.ReadTag();
            switch (field)
            {
                case 1 when type == WireType.Varint:
                    uid = reader.ReadInt64();
                    break;
                case 2 when type == WireType.LengthDelimited:
                    name = reader.ReadString();
                    break;
                case 10 when type == WireType.LengthDelimited:
                    var gift = new ProtobufReader(reader.ReadBytes());
                    while (!gift.IsEnd)
                    {
                        var (giftField, giftType) = gift.ReadTag();
                        switch (giftField)
                        {
                            case 1 when giftType == WireType.Varint:
                                giftId = gift.ReadInt64();
                                break;
                            case 2 when giftType == WireType.LengthDelimited:
                                giftName = gift.ReadString();
                                break;
                            case 3 when giftType == WireType.Varint:
                                count = gift.ReadInt64();
                                break;
                            case 7 when giftType == WireType.Varint:
                                total = gift.ReadInt64();
                                break;
                            case 8 when giftType == WireType.LengthDelimited:
                                coinType = gift.ReadString();
                                break;
                            case 18 when giftType == WireType.LengthDelimited:
                                action = gift.ReadString();
                                break;
                            default:
                                gift.Skip(giftType);
                                break;
                        }
                    }
                    break;
                default:
                    reader.Skip(type);
                    break;
            }
        }
        return new LiveGiftMessage(root, "SEND_GIFT_V2", uid, name, giftId, giftName, (int)count, action, coinType, total);
    }

    private static LiveInteractKind ToInteractKind(long value) =>
        value is >= 1 and <= 5 ? (LiveInteractKind)value : LiveInteractKind.Unknown;

    private static DateTimeOffset? FromUnixSeconds(long seconds) =>
        seconds > 0 ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;

    private static string Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;

    private static long Long(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? AsLong(value) : 0;

    private static long AsLong(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number when value.TryGetInt64(out var number) => number,
        JsonValueKind.Number => (long)value.GetDouble(),
        JsonValueKind.String when long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
        JsonValueKind.True => 1,
        _ => 0,
    };
}
