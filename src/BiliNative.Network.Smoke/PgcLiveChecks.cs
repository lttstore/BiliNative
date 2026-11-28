using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using BiliNative.Network.Live;
using BiliNative.Network.Models;
using BiliNative.Network.Session;

namespace BiliNative.Network.Smoke;

/// <summary>
/// Checks of the PGC and live layer: offline packet codec and message parser assertions, then read-only calls of
/// the season, episode stream and live room APIs, and an anonymous listen on a public room's message stream.
/// Usage: BiliNative.Network.Smoke pgc-live [--login] [--season id] [--room id] [--listen seconds]
/// --login reads the app's saved login (read only) for the PGC calls; the message stream stays anonymous.
/// </summary>
internal static class PgcLiveChecks
{
    // 凡人修仙传 (国创): free episodes that are not region restricted outside mainland China.
    private const long DefaultSeasonId = 28747;

    private static int s_failures;

    public static async Task<int> RunAsync(string[] args)
    {
        var useLogin = args.Contains("--login");
        var seasonId = LongArg(args, "--season") ?? DefaultSeasonId;
        var roomId = LongArg(args, "--room");
        var listenSeconds = (int)(LongArg(args, "--listen") ?? 30);

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var ct = cts.Token;

        Step("Live packet codec (offline)", CodecChecks);
        Step("Live message parser (offline)", ParserChecks);

        using var anonymous = new BiliClient(new BiliClientOptions(), new InMemoryDeviceIdentityStore());
        using var pgcClient = useLogin ? CreateLoggedInClient() : null;
        var pgc = pgcClient ?? anonymous;
        Console.WriteLine();
        Console.WriteLine($"PGC calls are {(pgcClient is null ? "anonymous" : "made with the saved login")}; live calls are anonymous.");

        var season = await StepAsync($"PGC season by season_id {seasonId}", async () =>
        {
            var s = await pgc.Pgc.GetSeasonAsync(seasonId, ct);
            PrintSeason(s);
            return s;
        });

        var free = season?.Episodes.FirstOrDefault(e => e.Access == PgcEpisodeAccess.Free && e.BadgeText is null)
            ?? season?.Episodes.FirstOrDefault(e => e.Access == PgcEpisodeAccess.Free);
        var vip = season?.Episodes.FirstOrDefault(e => e.Access == PgcEpisodeAccess.VipOnly);

        await StepAsync($"PGC season by ep_id {free?.EpisodeId}", async () =>
        {
            var s = await pgc.Pgc.GetSeasonByEpisodeAsync(free!.EpisodeId, ct);
            var found = s.FindEpisode(free.EpisodeId);
            Assert(s.SeasonId == seasonId, $"ep_id resolves to season {s.SeasonId}");
            Assert(found is not null && found.Cid == free.Cid, "the episode is found with the same cid");
            return s;
        });

        await StepAsync("PGC user status", async () =>
        {
            var status = await pgc.Pgc.GetUserStatusAsync(seasonId, ct);
            Console.WriteLine($"  logged in {status.IsLoggedIn}, following {status.IsFollowing} (status {status.FollowStatus}), paid {status.HasPaid}, area limited {status.IsAreaLimited}, progress present {status.LastEpisodeId > 0}");
            return status;
        });

        await StepAsync($"PGC play URL, free episode {free?.EpisodeId}", async () =>
        {
            var play = await pgc.Pgc.GetPlayUrlAsync(new PgcPlayUrlRequest { EpisodeId = free!.EpisodeId, Cid = free.Cid, Quality = VideoQuality.K8 }, ct);
            PrintPgcPlayUrl(play);
            Assert(!play.IsPreview, "a free episode plays whole");
            Assert(play.Stream.IsDash && play.Stream.Videos.Count > 0 && play.Stream.Audios.Count > 0, "DASH video and audio are issued");
            Assert(play.Stream.ExpiresAt is not null, "the stream URLs carry a deadline");
            Assert(play.Cid == free.Cid && play.Aid == free.Aid, "the answer names the same aid / cid as the season");
            return play;
        });

        if (vip is not null)
        {
            await StepAsync($"PGC play URL, big-member episode {vip.EpisodeId}", async () =>
            {
                try
                {
                    var play = await pgc.Pgc.GetPlayUrlAsync(new PgcPlayUrlRequest { EpisodeId = vip.EpisodeId, Cid = vip.Cid }, ct);
                    PrintPgcPlayUrl(play);
                    return play;
                }
                catch (BiliApiException ex) when (ex.Code == BiliErrorCodes.PgcPlaybackDenied)
                {
                    Console.WriteLine($"  denied: {ex.Code} {ex.BiliMessage}");
                    return null!;
                }
            });
        }

        await StepAsync("PGC play URL, region-restricted episode (名侦探柯南 ep321808)", async () =>
        {
            try
            {
                var play = await pgc.Pgc.GetPlayUrlAsync(new PgcPlayUrlRequest { EpisodeId = 321808 }, ct);
                Console.WriteLine($"  playable here: preview {play.IsPreview}, {play.Stream.Videos.Count} videos");
            }
            catch (BiliApiException ex) when (ex.Code == BiliErrorCodes.PgcPlaybackDenied)
            {
                Console.WriteLine($"  denied as expected outside mainland China: {ex.Code} {ex.BiliMessage}");
            }
            return string.Empty;
        });

        var room = roomId ?? await StepAsync("Live: busiest recommended room", async () =>
        {
            var page = await anonymous.Live.GetRoomsAsync(0, 0, 1, 30, ct);
            var top = page.Rooms.MaxBy(r => r.Online) ?? throw new InvalidOperationException("No live room listed.");
            Console.WriteLine($"  room {top.RoomId}, popularity {top.Online:N0}, area {top.AreaName}");
            return (long?)top.RoomId;
        }) ?? 21452505;

        await StepAsync($"Live room status {room}", async () =>
        {
            var status = await anonymous.Live.GetRoomStatusAsync(room, ct);
            Console.WriteLine($"  long id {status.RoomId}, short id {status.ShortId}, status {status.Status}, hidden {status.IsHidden}, locked {status.IsLocked}, encrypted {status.IsEncrypted}");
            return status;
        });

        await StepAsync($"Live room info {room}", async () =>
        {
            var info = await anonymous.Live.GetRoomInfoAsync(room, ct);
            Console.WriteLine($"  status {info.Status} since {info.LiveStartedAt:u}, popularity {info.Online:N0}, followers {info.Followers:N0}, {info.ParentAreaName}/{info.AreaName}, portrait {info.IsPortrait}, tags {info.Tags.Count}");
            Assert(info.RoomId == room || info.ShortId == room, "the room answers under its id");
            return info;
        });

        await StepAsync($"Live play info {room}", async () =>
        {
            var play = await anonymous.Live.GetPlayInfoAsync(new LivePlayRequest { RoomId = room }, ct);
            Console.WriteLine($"  status {play.Status}, portrait {play.IsPortrait}, encrypted {play.IsEncrypted}, expires {play.ExpiresAt:u}");
            Console.WriteLine($"  qualities: {string.Join(", ", play.Qualities.Select(q => $"{q.Qn}={q.Description}"))}");
            foreach (var stream in play.Streams)
            {
                Console.WriteLine($"  {stream.Protocol,-10} {stream.Format,-4} {stream.Codec,-4} qn {stream.CurrentQn} accept [{string.Join(",", stream.AcceptQn)}] lines {stream.Lines.Count} ({string.Join(", ", stream.Lines.Select(l => new Uri(l.Url).Host))})");
            }
            Assert(play.Status != LiveStatus.Live || play.Streams.Count > 0, "a live room issues streams");
            Assert(play.Streams.All(s => s.Lines.All(l => Uri.TryCreate(l.Url, UriKind.Absolute, out _))), "every line joins into an absolute URL");
            return play;
        });

        await StepAsync($"Live danmaku server info {room}", async () =>
        {
            var info = await anonymous.Live.GetDanmakuServerInfoAsync(room, ct);
            Console.WriteLine($"  token length {info.Token.Length}, hosts: {string.Join(", ", info.Hosts.Select(h => $"{h.Host}:{h.WssPort}"))}");
            Assert(info.Hosts.Count > 0, "servers are listed");
            return info;
        });

        await StepAsync($"Live message stream {room} (anonymous, {listenSeconds} s)", () => ListenAsync(anonymous, room, listenSeconds, ct));

        Console.WriteLine();
        Console.WriteLine(s_failures == 0 ? "ALL STEPS PASSED" : $"{s_failures} STEP(S) FAILED");
        return s_failures == 0 ? 0 : 1;
    }

    private static BiliClient CreateLoggedInClient()
    {
        var cookies = SavedLogin.Load() ?? throw new InvalidOperationException($"No saved login at {SavedLogin.StorePath}.");
        var client = new BiliClient(new BiliClientOptions(), new InMemoryDeviceIdentityStore());
        client.Session.ImportAuthCookies(cookies);
        if (!client.Session.IsAuthenticated)
        {
            client.Dispose();
            throw new InvalidOperationException("The saved login has expired.");
        }
        return client;
    }

    private static async Task<string> ListenAsync(BiliClient client, long room, int seconds, CancellationToken ct)
    {
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var typed = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var states = new List<string>();
        var errors = new List<string>();
        long? popularity = null;
        int danmaku = 0, maskedNames = 0, zeroUids = 0;
        var gate = new Lock();
        var listener = new LiveMessageClient(client, room, new LiveMessageClientOptions { Log = line => Console.WriteLine($"  [client] {line}") });
        listener.StateChanged += (state, reason) =>
        {
            lock (gate)
            {
                states.Add(reason is null ? state.ToString() : $"{state} ({reason})");
            }
        };
        listener.PopularityReceived += value => popularity = value;
        listener.MessageError += ex =>
        {
            lock (gate)
            {
                errors.Add(ex.Message);
            }
        };
        listener.MessageReceived += message =>
        {
            lock (gate)
            {
                counts[message.Command] = counts.GetValueOrDefault(message.Command) + 1;
                if (message.Command == "LOG_IN_NOTICE" && counts[message.Command] == 1)
                {
                    Console.WriteLine($"  LOG_IN_NOTICE: {message.Raw.GetProperty("data")}");
                }
                if (message.GetType() != typeof(LiveMessage))
                {
                    typed[message.GetType().Name] = typed.GetValueOrDefault(message.GetType().Name) + 1;
                }
                if (message is LiveDanmakuMessage d)
                {
                    danmaku++;
                    if (d.UserName.Contains('*'))
                    {
                        maskedNames++;
                    }
                    if (d.Uid == 0)
                    {
                        zeroUids++;
                    }
                }
            }
        };

        using var listen = CancellationTokenSource.CreateLinkedTokenSource(ct);
        listen.CancelAfter(TimeSpan.FromSeconds(seconds));
        var watch = Stopwatch.StartNew();
        await listener.RunAsync(listen.Token);

        lock (gate)
        {
            Console.WriteLine($"  listened {watch.Elapsed.TotalSeconds:0.0} s; states: {string.Join(" -> ", states)}");
            Console.WriteLine($"  heartbeat popularity: {(popularity is null ? "none" : popularity.Value.ToString("N0"))}");
            Console.WriteLine($"  commands ({counts.Values.Sum()} messages):");
            foreach (var (command, count) in counts.OrderByDescending(p => p.Value))
            {
                Console.WriteLine($"    {count,6}  {command}");
            }
            Console.WriteLine($"  typed: {string.Join(", ", typed.Select(p => $"{p.Key} {p.Value}"))}");
            Console.WriteLine($"  danmaku {danmaku}: masked names {maskedNames}, uid 0 {zeroUids}");
            Console.WriteLine($"  parse errors: {errors.Count}{(errors.Count > 0 ? " (" + errors[0] + ")" : string.Empty)}");
            Assert(states.Contains(nameof(LiveConnectionState.Connected)), "the anonymous connection was authenticated");
            Assert(counts.Count > 0, "messages arrived");
            Assert(errors.Count == 0, "every message parsed");
        }
        return string.Empty;
    }

    private static void CodecChecks()
    {
        // Header layout of a heartbeat as the web client sends it.
        var heartbeat = LivePacketCodec.Encode(LiveOperation.Heartbeat, "[object Object]");
        Assert(heartbeat.Length == 31, "heartbeat is 16 + 15 bytes");
        Assert(Convert.ToHexString(heartbeat.AsSpan(0, 16)) == "0000001F001000010000000200000001", "heartbeat header is big-endian length/16/1/2/1");

        var auth = LivePacketCodec.Decode(LivePacketCodec.Encode(LiveOperation.Auth, "{\"roomid\":1}"));
        Assert(auth is [{ Operation: LiveOperation.Auth, Version: LiveProtocolVersion.Plain, Sequence: 1 }] && auth[0].BodyText == "{\"roomid\":1}", "a packet round-trips");

        var reply = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(reply, 123456);
        var popularity = LivePacketCodec.Decode(LivePacketCodec.Encode(LiveOperation.HeartbeatReply, reply));
        Assert(popularity[0].Popularity == 123456, "a heartbeat reply carries the popularity");

        // Two messages in one zlib batch and two in one brotli batch, sent in the same WebSocket message.
        var inner = Concat(
            LivePacketCodec.Encode(LiveOperation.Message, "{\"cmd\":\"A\"}", LiveProtocolVersion.Json),
            LivePacketCodec.Encode(LiveOperation.Message, "{\"cmd\":\"B\"}", LiveProtocolVersion.Json));
        var frame = Concat(
            LivePacketCodec.Encode(LiveOperation.Message, Compress(inner, brotli: false), LiveProtocolVersion.Zlib, 0),
            LivePacketCodec.Encode(LiveOperation.Message, Compress(inner, brotli: true), LiveProtocolVersion.Brotli, 0),
            LivePacketCodec.Encode(LiveOperation.AuthReply, "{\"code\":0}"));
        var packets = LivePacketCodec.Decode(frame);
        Assert(packets.Count == 5, $"zlib + brotli batches expand to 4 messages plus the auth reply (got {packets.Count})");
        Assert(string.Join(",", packets.Take(4).Select(p => p.BodyText)) == "{\"cmd\":\"A\"},{\"cmd\":\"B\"},{\"cmd\":\"A\"},{\"cmd\":\"B\"}", "messages keep their order");
        Assert(packets.Take(4).All(p => p.Operation == LiveOperation.Message && p.Version == LiveProtocolVersion.Json), "expanded packets are plain JSON messages");
        Assert(packets[4].Operation == LiveOperation.AuthReply, "a packet after a batch is read");

        Assert(Throws(() => LivePacketCodec.Decode(heartbeat.AsSpan(0, 10))), "a truncated header is rejected");
        Assert(Throws(() => LivePacketCodec.Decode(heartbeat.AsSpan(0, 20))), "a length beyond the data is rejected");
        Assert(Throws(() => LivePacketCodec.Decode(LivePacketCodec.Encode(LiveOperation.Message, [1, 2, 3], LiveProtocolVersion.Zlib))), "a corrupt zlib batch is rejected");
    }

    private static void ParserChecks()
    {
        var danmaku = LiveMessageParser.Parse(Encoding.UTF8.GetBytes(
            """{"cmd":"DANMU_MSG:4:0:2:2:2:0","info":[[0,1,25,16777215,1795200000000,0,0,"",0,0,0,"",0,{"url":"https://i0.hdslb.com/e.png"}],"hello",[42,"viewer",0,0,0,10000,1,""],[21,"medal","anchor",1,0,"",0,0,0,0,0,1,0],[10,0,9868950,">50000"],["",""],0,3]}"""));
        Assert(danmaku is LiveDanmakuMessage
        {
            Command: "DANMU_MSG", Uid: 42, UserName: "viewer", Text: "hello", Mode: 1, FontSize: 25, Color: 16777215,
            EmoticonUrl: "https://i0.hdslb.com/e.png", MedalName: "medal", MedalLevel: 21, GuardLevel: 3,
        }, "DANMU_MSG with a suffix, sticker, medal and guard level");

        var gift = LiveMessageParser.Parse(Encoding.UTF8.GetBytes(
            """{"cmd":"SEND_GIFT","data":{"uid":"7","uname":"u","giftId":31036,"giftName":"小花花","num":5,"action":"投喂","coin_type":"gold","total_coin":500}}"""));
        Assert(gift is LiveGiftMessage { Uid: 7, GiftId: 31036, GiftName: "小花花", Count: 5, CoinType: "gold", TotalCoin: 500 }, "SEND_GIFT with a numeric string uid");

        // uname "b", gift { id 31164, name "flower", num 2, total 200, coin "gold", action "go" }.
        byte[] giftPb =
        [
            0x12, 0x01, (byte)'b', 0x52, 0x1C,
            0x08, 0xBC, 0xF3, 0x01, 0x12, 0x06, .. "flower"u8, 0x18, 0x02, 0x38, 0xC8, 0x01, 0x42, 0x04, .. "gold"u8, 0x92, 0x01, 0x02, .. "go"u8,
        ];
        var giftV2 = LiveMessageParser.Parse(Encoding.UTF8.GetBytes(
            """{"cmd":"SEND_GIFT_V2","data":{"pb":"PB"}}""".Replace("PB", Convert.ToBase64String(giftPb), StringComparison.Ordinal)));
        Assert(giftV2 is LiveGiftMessage { Command: "SEND_GIFT_V2", Uid: 0, UserName: "b", GiftId: 31164, GiftName: "flower", Count: 2, TotalCoin: 200, CoinType: "gold", Action: "go" }, "SEND_GIFT_V2 protobuf body");

        var sc = LiveMessageParser.Parse(Encoding.UTF8.GetBytes(
            """{"cmd":"SUPER_CHAT_MESSAGE","data":{"id":9,"uid":3,"price":30,"message":"hi","time":60,"start_time":1795200000,"background_bottom_color":"#2A60B2","user_info":{"uname":"sc"}}}"""));
        Assert(sc is LiveSuperChatMessage { Id: 9, Price: 30, DurationSeconds: 60, UserName: "sc", Text: "hi" }, "SUPER_CHAT_MESSAGE");

        // uid 5, uname "ab", msg_type 2, timestamp 1795200000.
        var pb = Convert.ToBase64String([0x08, 0x05, 0x12, 0x02, (byte)'a', (byte)'b', 0x28, 0x02, 0x38, 0x80, 0xA8, 0x82, 0xD8, 0x06]);
        var interact = LiveMessageParser.Parse(Encoding.UTF8.GetBytes("""{"cmd":"INTERACT_WORD_V2","data":{"pb":"PB"}}""".Replace("PB", pb, StringComparison.Ordinal)));
        Assert(interact is LiveInteractMessage { Uid: 5, UserName: "ab", Kind: LiveInteractKind.Follow } i && i.At == DateTimeOffset.FromUnixTimeSeconds(1795200000), "INTERACT_WORD_V2 protobuf body");

        var online = LiveMessageParser.Parse(Encoding.UTF8.GetBytes("""{"cmd":"ONLINE_RANK_COUNT","data":{"count":1234,"online_count":5678}}"""));
        Assert(online is LiveOnlineCountMessage { Count: 1234, OnlineCount: 5678 }, "ONLINE_RANK_COUNT");

        var preparing = LiveMessageParser.Parse(Encoding.UTF8.GetBytes("""{"cmd":"PREPARING","roomid":"1"}"""));
        Assert(preparing is LiveStatusChangeMessage { IsLive: false }, "PREPARING");

        var other = LiveMessageParser.Parse(Encoding.UTF8.GetBytes("""{"cmd":"STOP_LIVE_ROOM_LIST","data":{"room_id_list":[1]}}"""));
        Assert(other.GetType() == typeof(LiveMessage) && other.Raw.GetProperty("data").GetProperty("room_id_list")[0].GetInt32() == 1, "other commands keep their raw JSON");

        Assert(Throws(() => LiveMessageParser.Parse("{\"data\":1}"u8)), "a message without cmd is rejected");
    }

    private static void PrintSeason(PgcSeason s)
    {
        Console.WriteLine($"  ss{s.SeasonId} md{s.MediaId} {s.Type} \"{s.Title}\" / \"{s.SeasonTitle}\" score {s.Score} finished {s.IsFinished} \"{s.UpdateNote}\"");
        Console.WriteLine($"  styles {string.Join("/", s.Styles)}, areas {string.Join("/", s.Areas)}, followers {s.Stat.Followers:N0} ({s.Stat.FollowText}), views {s.Stat.Views:N0}, danmaku {s.Stat.Danmaku:N0}");
        Console.WriteLine($"  rights: can watch {s.Rights.CanWatch}, download {s.Rights.AllowDownload} (vip only {s.Rights.OnlyVipDownload}), comments {s.Rights.AllowComments}; payment tip \"{s.PaymentTip}\"");
        Console.WriteLine($"  episodes {s.Episodes.Count}: {string.Join(", ", s.Episodes.GroupBy(e => (e.Access, e.BadgeText)).Select(g => $"{g.Key.Access}/{g.Key.BadgeText ?? "-"} x{g.Count()}"))}");
        var first = s.Episodes.FirstOrDefault();
        if (first is not null)
        {
            Console.WriteLine($"  first: ep{first.EpisodeId} av{first.Aid} {first.Bvid} cid {first.Cid} \"{first.ShowTitle}\" {first.DurationSeconds}s {first.Width}x{first.Height} op {first.Opening} ed {first.Ending}");
        }
        Console.WriteLine($"  sections: {string.Join(", ", s.Sections.Select(x => $"{x.Title}(type {x.Type}) x{x.Episodes.Count}"))}");
        Console.WriteLine($"  series: {string.Join(", ", s.Series.Select(x => $"ss{x.SeasonId} {x.Title}"))}");
        Console.WriteLine($"  publisher: {s.Publisher?.Name ?? "-"}; viewer: logged in {s.UserStatus.IsLoggedIn}, following {s.UserStatus.IsFollowing}");
    }

    private static void PrintPgcPlayUrl(PgcPlayUrl play)
    {
        var p = play.Stream;
        Console.WriteLine($"  ep{play.EpisodeId} ss{play.SeasonId} {play.SeasonType} av{play.Aid} cid {play.Cid} status {play.EpisodeStatus} preview {play.IsPreview} drm {play.IsDrm}");
        Console.WriteLine($"  default qn {p.Quality} format {p.Format}, length {p.TimeLengthMilliseconds} ms, playable {play.PlayableMilliseconds} ms");
        Console.WriteLine($"  accept: {string.Join(", ", p.AcceptQualities.Select(q => $"{q.Quality}={q.Description}"))}");
        Console.WriteLine($"  dash videos: {string.Join(", ", p.Videos.Select(v => $"{v.Id}/{v.CodecId} {v.Width}x{v.Height}"))}");
        Console.WriteLine($"  audios: {string.Join(", ", p.Audios.Select(a => a.Id))}; dolby {p.DolbyType}; flac {(p.FlacAudio is null ? "none" : "yes")}; durl {p.ProgressiveSegments.Count}");
        Console.WriteLine($"  clips: {string.Join(", ", play.Clips.Select(c => $"{c.Kind} {c.Range.StartSeconds}-{c.Range.EndSeconds}"))}; expires {p.ExpiresAt:u}");
        Console.WriteLine($"  hosts: {string.Join(", ", p.AllStreamUrls.Select(u => new Uri(u).Host).Distinct())}");
    }

    private static void Step(string name, Action action)
    {
        Console.WriteLine();
        Console.WriteLine($"== {name}");
        try
        {
            action();
        }
        catch (Exception ex)
        {
            s_failures++;
            Console.WriteLine($"  FAILED: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static async Task<T?> StepAsync<T>(string name, Func<Task<T>> action)
    {
        Console.WriteLine();
        Console.WriteLine($"== {name}");
        try
        {
            return await action();
        }
        catch (Exception ex)
        {
            s_failures++;
            Console.WriteLine($"  FAILED: {ex.GetType().Name}: {ex.Message}");
            return default;
        }
    }

    private static void Assert(bool condition, string name)
    {
        Console.WriteLine($"  [{(condition ? "ok" : "FAIL")}] {name}");
        if (!condition)
        {
            s_failures++;
        }
    }

    private static bool Throws(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (FormatException)
        {
            return true;
        }
    }

    private static byte[] Compress(byte[] data, bool brotli)
    {
        using var output = new MemoryStream();
        using (Stream encoder = brotli ? new BrotliStream(output, CompressionLevel.Optimal) : new ZLibStream(output, CompressionLevel.Optimal))
        {
            encoder.Write(data);
        }
        return output.ToArray();
    }

    private static byte[] Concat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    private static long? LongArg(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length && long.TryParse(args[index + 1], out var value) ? value : null;
    }
}
