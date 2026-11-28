using System.Text;
using BiliNative.Network;
using BiliNative.Network.Media;
using BiliNative.Network.Models;
using BiliNative.Network.Session;
using BiliNative.Network.Smoke;

// Live smoke test of BiliNative.Network against the public web API, preceded by offline checks.
// Usage: BiliNative.Network.Smoke [--store <device.json path>] [--login] [--offline]
//        BiliNative.Network.Smoke --account-sync [--write] [--video <BV id>] [--session <session.bin path>]
//        BiliNative.Network.Smoke pgc-live [--login] [--season id] [--room id] [--listen seconds] (see PgcLiveChecks)
//   --offline  runs the offline checks only.
//   --login    runs the read-only steps as the account the app has saved (session.bin is read, never written);
//              the dynamic checks then print type statistics only, never dynamic content, names or ids.
// --account-sync reads the test video's state with the app's saved login; --write also sends the reversible
// actions and reads each one back (see AccountSyncCheck).

Console.OutputEncoding = Encoding.UTF8;

if (args.Length > 0 && args[0] == "pgc-live")
{
    return await PgcLiveChecks.RunAsync(args);
}

Console.WriteLine("== Danmaku layout (offline)");
try
{
    DanmakuLayoutChecks.Run();
}
catch (InvalidOperationException ex)
{
    Console.WriteLine($"  FAILED: {ex.Message}");
    return 1;
}
Console.WriteLine();
Console.WriteLine("== Danmaku mask timeline (offline)");
try
{
    await DanmakuMaskChecks.RunAsync();
}
catch (InvalidOperationException ex)
{
    Console.WriteLine($"  FAILED: {ex.Message}");
    return 1;
}
if (args.Contains("--offline"))
{
    return 0;
}

var storePath = JsonFileDeviceIdentityStore.DefaultFilePath;
var sessionPath = AccountSyncCheck.DefaultSessionPath;
string? syncVideo = null;
var useLogin = args.Contains("--login");
for (var i = 0; i < args.Length - 1; i++)
{
    switch (args[i])
    {
        case "--store":
            storePath = args[i + 1];
            break;
        case "--session":
            sessionPath = args[i + 1];
            break;
        case "--video":
            syncVideo = args[i + 1];
            break;
    }
}
if (args.Contains("--account-sync"))
{
    return await AccountSyncCheck.RunAsync(sessionPath, syncVideo, write: args.Contains("--write"));
}

var failures = 0;
var options = new BiliClientOptions { Log = message => Console.WriteLine($"  [session] {message}") };
using var client = new BiliClient(options, new JsonFileDeviceIdentityStore(storePath));
using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
var ct = cts.Token;

async Task<T?> Step<T>(string name, Func<Task<T>> action)
    where T : class
{
    Console.WriteLine();
    Console.WriteLine($"== {name}");
    try
    {
        return await action();
    }
    catch (Exception ex)
    {
        failures++;
        Console.WriteLine($"  FAILED: {ex.GetType().Name}: {ex.Message}");
        return null;
    }
}

static string Short(string? value, int max = 40) =>
    string.IsNullOrEmpty(value) ? string.Empty : value.Length <= max ? value : value[..max] + "…";

await Step("Session bootstrap", async () =>
{
    await client.Session.EnsureReadyAsync(ct);
    var id = client.Session.Identity!;
    Console.WriteLine($"  store      : {storePath}");
    Console.WriteLine($"  buvid3     : {id.Buvid3[..8]}… (created {id.CreatedAt:u})");
    Console.WriteLine($"  buvid4     : {(id.Buvid4 is null ? "-" : "present")}, _uuid/buvid_fp/b_lsid set: {client.Session.GetCookie("_uuid") is not null}/{client.Session.GetCookie("buvid_fp") is not null}/{client.Session.GetCookie("b_lsid") is not null}");
    Console.WriteLine($"  bili_ticket: {(id.BiliTicket is null ? "missing" : $"expires {DateTimeOffset.FromUnixTimeSeconds(id.BiliTicketExpires):u}")}");
    Console.WriteLine($"  WBI key    : fetched {id.WbiKeysFetchedAt:u}");
    Console.WriteLine($"  logged in  : {client.Session.IsAuthenticated}");
    return id;
});

if (useLogin)
{
    await Step("Saved login", async () =>
    {
        var cookies = SavedLogin.Load() ?? throw new InvalidOperationException($"No saved login at {SavedLogin.StorePath}.");
        client.Session.ImportAuthCookies(cookies);
        var profile = await client.Account.GetProfileAsync(ct) ?? throw new InvalidOperationException("The saved login is no longer valid.");
        Console.WriteLine($"  {cookies.Count} cookies imported; profile loaded (vip {profile.IsVip}); logged in: {client.Session.IsAuthenticated}");
        return profile;
    });
}

var selectedCursor = new SelectedFeedCursor();
var selected1 = await Step("Selected (精选) page 1", async () =>
{
    var freshType = selectedCursor.FreshType;
    var page = await client.Home.GetSelectedAsync(selectedCursor, ct);
    Console.WriteLine($"  fresh_type {freshType}: {page.Items.Count} playable (raw {page.RawItemCount}); next fresh_idx={selectedCursor.PageIndex} fresh_type={selectedCursor.FreshType}");
    foreach (var item in page.Items.Take(4))
    {
        Console.WriteLine($"  - {item.Bvid} cid {item.Cid} {Short(item.Title)} | {TimeSpan.FromSeconds(item.DurationSeconds)} | {item.Owner.Name} | face {(item.Owner.FaceUrl.Length > 0 ? "yes" : "no")}");
    }

    if (page.Items.Count == 0 || page.Items.Any(i => i.Cid <= 0 || i.Aid <= 0))
    {
        throw new InvalidOperationException("Page 1 returned no playable video, or one without a cid.");
    }

    return page;
});

await Step("Selected (精选) page 2", async () =>
{
    var freshType = selectedCursor.FreshType;
    var page = await client.Home.GetSelectedAsync(selectedCursor, ct);
    var overlap = selected1 is null ? 0 : page.Items.Count(i => selected1.Items.Any(p => p.Aid == i.Aid));
    Console.WriteLine($"  fresh_type {freshType}: {page.Items.Count} new (raw {page.RawItemCount}), overlap with page 1: {overlap}");
    if (page.Items.Count == 0)
    {
        throw new InvalidOperationException("Page 2 returned no new videos.");
    }

    return page;
});

await Step("Selected (精选) refresh", async () =>
{
    selectedCursor.Reset();
    var freshType = selectedCursor.FreshType;
    var page = await client.Home.GetSelectedAsync(selectedCursor, ct);
    Console.WriteLine($"  fresh_type {freshType}: {page.Items.Count} playable (raw {page.RawItemCount}), first {page.Items.FirstOrDefault()?.Bvid}");
    return page;
});

var cursor = new HomeFeedCursor();
var page1 = await Step("Home feed page 1", async () =>
{
    var page = await client.Home.GetRecommendAsync(cursor, ct);
    Console.WriteLine($"  {page.Items.Count} videos (raw {page.RawItemCount}); cursor fresh_idx={cursor.FreshIndex} fetch_row={cursor.FetchRow} brush={cursor.Brush}");
    foreach (var item in page.Items.Take(3))
    {
        Console.WriteLine($"  - {item.Bvid} {Short(item.Title)} | {TimeSpan.FromSeconds(item.DurationSeconds)} | {item.Owner.Name} | view {item.Stat.View:N0} | {item.RecommendReason ?? "-"}");
    }

    return page;
});

var page2 = await Step("Home feed page 2 (same cursor)", async () =>
{
    var page = await client.Home.GetRecommendAsync(cursor, ct);
    var overlap = page1 is null ? 0 : page.Items.Count(i => page1.Items.Any(p => p.Bvid == i.Bvid));
    Console.WriteLine($"  {page.Items.Count} new videos (raw {page.RawItemCount}), overlap with page 1: {overlap}; seen total {cursor.SeenCount}");
    foreach (var item in page.Items.Take(3))
    {
        Console.WriteLine($"  - {item.Bvid} {Short(item.Title)}");
    }

    if (page.Items.Count == 0)
    {
        throw new InvalidOperationException("Page 2 returned no new items.");
    }

    return page;
});

var target = page1?.Items.FirstOrDefault();
var detail = await Step($"Video detail {target?.Bvid}", async () =>
{
    var bvid = target?.Bvid ?? "BV1rp4y1e745";
    var d = await client.Video.GetDetailAsync(bvid, ct);
    Console.WriteLine($"  {d.Bvid} av{d.Aid} \"{Short(d.Title)}\" by {d.Owner.Name} ({d.OwnerFollowerCount:N0} followers)");
    Console.WriteLine($"  stat: view {d.Stat.View:N0}, like {d.Stat.Like:N0}, coin {d.Stat.Coin:N0}, fav {d.Stat.Favorite:N0}, reply {d.Stat.Reply:N0}");
    Console.WriteLine($"  pages: {d.Pages.Count} (first cid {d.Pages.FirstOrDefault()?.Cid}, {d.Width}x{d.Height}); desc {d.Description.Length} chars");
    Console.WriteLine($"  tags: {string.Join(", ", d.Tags.Take(6).Select(t => t.Name))}");
    Console.WriteLine(d.UgcSeason is { } s
        ? $"  collection: \"{Short(s.Title)}\" {s.EpisodeCount} episodes in {s.Sections.Count} section(s)"
        : "  collection: none");
    Console.WriteLine($"  related: {d.Related.Count}, first: {Short(d.Related.FirstOrDefault()?.Title)}");
    return d;
});

void PrintPlayUrl(PlayUrlInfo play)
{
    Console.WriteLine($"  default qn {play.Quality}, accept: {string.Join(", ", play.AcceptQualities.Select(q => $"{q.Quality}={q.Description}"))}");
    foreach (var v in play.Videos)
    {
        Console.WriteLine($"  V {v.Id,3} codecid {v.CodecId,2} {v.Codecs,-20} {v.Width}x{v.Height} @{v.FrameRate} {v.Bandwidth / 1000} kbps init {v.Initialization} sidx {v.IndexRange} backups {v.BackupUrls.Count}");
    }

    Console.WriteLine($"  A {string.Join(", ", play.Audios.Select(a => $"{a.Id} {a.Codecs} {a.Bandwidth / 1000}kbps"))}");
    Console.WriteLine($"  dolby type {play.DolbyType} ({play.DolbyAudios.Count} streams), flac: {(play.FlacAudio is null ? "none" : "yes")}, durl: {play.ProgressiveSegments.Count}");
    Console.WriteLine($"  expires at {play.ExpiresAt:u}");
}

await Step("Play URL (fnval=4048, fourk=1)", async () =>
{
    var request = new PlayUrlRequest { Bvid = detail?.Bvid ?? "BV1rp4y1e745", Cid = detail?.Cid ?? 244954665 };
    var p = await client.Player.GetPlayUrlAsync(request, ct);
    PrintPlayUrl(p);
    Console.WriteLine("  hosts:");
    foreach (var host in StreamHostExtractor.ExtractHosts(p))
    {
        Console.WriteLine($"    {host.Host}{(host.Port is { } port ? ":" + port : "")} kind={host.Kind} candidate={host.IsSwitchCandidate} urls={host.UrlCount} primary={host.IsPrimary}");
    }

    return p;
});

await Step("Play URL with try_look=1", async () =>
{
    var request = new PlayUrlRequest { Bvid = detail?.Bvid ?? "BV1rp4y1e745", Cid = detail?.Cid ?? 244954665, TryLook = true };
    var p = await client.Player.GetPlayUrlAsync(request, ct);
    Console.WriteLine($"  video qualities returned: {string.Join(", ", p.Videos.Select(v => v.Id).Distinct())}");
    return p;
});

await Step("Danmaku mask (BV1Fg411D7Jy, 16:9 dance video)", async () =>
{
    var video = await client.Video.GetDetailAsync("BV1Fg411D7Jy", ct);
    var info = await client.Player.GetPlayerInfoAsync(video.Aid, video.Cid, ct);
    var source = info.DanmakuMask ?? throw new InvalidOperationException("No dm_mask for a video known to have one.");
    Console.WriteLine($"  {info.Chapters.Count} chapters: {string.Join(", ", info.Chapters.Take(4).Select(c => $"{c.StartSeconds:0}-{c.EndSeconds:0} {c.Title}"))} ...");
    if (info.Chapters.Count < 2 || info.Chapters[0].StartSeconds != 0 || info.Chapters.Any(c => c.Title.Length == 0)
        || info.Chapters.Zip(info.Chapters.Skip(1)).Any(p => p.Second.StartSeconds < p.First.EndSeconds))
    {
        throw new InvalidOperationException("Unexpected chapters for a video known to have them.");
    }
    Console.WriteLine($"  cid {source.Cid} fps {source.Fps} {source.Url.Split('?')[0]}");

    var index = await client.Danmaku.GetMaskIndexAsync(source, ct);
    var segments = index.Segments;
    Console.WriteLine($"  {segments.Count} segments, {index.FileLength:N0} bytes, first at {segments[0].Offset}, starts {string.Join(", ", segments.Take(4).Select(s => s.StartMilliseconds))} ...");
    if (segments[0].Offset != 16 + (16 * segments.Count) || segments.Zip(segments.Skip(1)).Any(p => p.Second.StartMilliseconds <= p.First.StartMilliseconds))
    {
        throw new InvalidOperationException("Unexpected segment table.");
    }

    foreach (var segment in new[] { 0, segments.Count / 2 })
    {
        var frames = await client.Danmaku.GetMaskFramesAsync(index, segment, 1, ct);
        var end = segment + 1 < segments.Count ? segments[segment + 1].StartMilliseconds : long.MaxValue;
        var interval = (frames[^1].TimeMilliseconds - frames[0].TimeMilliseconds) / (double)Math.Max(1, frames.Count - 1);
        Console.WriteLine($"  segment {segment}: {frames.Count} frames {frames[0].TimeMilliseconds}..{frames[^1].TimeMilliseconds} ms, every {interval:0.0} ms");
        if (frames.Zip(frames.Skip(1)).Any(p => p.Second.TimeMilliseconds < p.First.TimeMilliseconds)
            || frames[^1].TimeMilliseconds >= end
            || Math.Abs(interval - (1000.0 / source.Fps)) > 0.4 * 1000 / source.Fps)
        {
            throw new InvalidOperationException("Frame times do not follow the mask's frame rate.");
        }

        foreach (var frame in new[] { frames[0], frames[frames.Count / 2], frames[^1] })
        {
            var shape = DanmakuMaskShape.Parse(frame.Svg);
            var pixels = shape.Rasterize((int)shape.ViewBox.Width, (int)shape.ViewBox.Height);
            var shown = pixels.Count(static p => p != 0) / (double)pixels.Length;
            var centre = shape.Contains(shape.ViewBox.Width / 2, shape.ViewBox.Height / 2);
            Console.WriteLine($"    {frame.TimeMilliseconds,6} ms: view box {shape.ViewBox.Width}x{shape.ViewBox.Height}, {shape.Contours.Count} contours, danmaku shown on {shown:P0}, centre {(centre ? "shown" : "masked")}");
            if (shape.ViewBox.Width != 320 || shape.ViewBox.Height != 180 || shape.Contours.Count == 0 || shown is < 0.05 or > 0.995)
            {
                throw new InvalidOperationException("Unexpected mask frame.");
            }
        }
    }
    return index;
});

await Step("No danmaku mask (BV1sKZPYBEud)", async () =>
{
    var video = await client.Video.GetDetailAsync("BV1sKZPYBEud", ct);
    var info = await client.Player.GetPlayerInfoAsync(video.Aid, video.Cid, ct);
    Console.WriteLine($"  dm_mask: {(info.DanmakuMask is null ? "none" : info.DanmakuMask.Url)}, chapters: {info.Chapters.Count}");
    if (info.DanmakuMask is not null)
    {
        throw new InvalidOperationException("Expected no danmaku mask.");
    }
    if (info.Chapters.Count != 0)
    {
        throw new InvalidOperationException("Expected no chapters.");
    }
    return info;
});

await Step("Search default keyword", async () =>
{
    var keyword = await client.Search.GetDefaultKeywordAsync(ct);
    Console.WriteLine($"  \"{keyword.ShowName}\" -> {keyword.Keyword} ({keyword.Url})");
    return keyword;
});

await Step("Hot search", async () =>
{
    var hot = await client.Search.GetHotSearchAsync(10, ct);
    Console.WriteLine($"  {hot.Count} entries: {string.Join(" | ", hot.Take(5).Select(h => $"{h.Position}.{Short(h.ShowName, 20)}"))}");
    return hot;
});

await Step("Search suggest \"原神\"", async () =>
{
    var suggestions = await client.Search.GetSuggestionsAsync("原神", ct);
    Console.WriteLine($"  {suggestions.Count} suggestions: {string.Join(" | ", suggestions.Take(5).Select(s => s.Text))}");
    return suggestions;
});

await Step("Search videos \"纪录片\" page 2", async () =>
{
    var page = await client.Search.SearchVideosAsync(new SearchVideoQuery("纪录片") { Page = 2 }, ct);
    Console.WriteLine($"  page {page.Page}/{page.TotalPages}, {page.TotalResults} results, {page.Items.Count} on this page");
    foreach (var item in page.Items.Take(3))
    {
        var marked = string.Concat(item.TitleSegments.Select(s => s.IsHighlighted ? $"[{s.Text}]" : s.Text));
        Console.WriteLine($"  - {item.Card.Bvid} {Short(marked)} | {TimeSpan.FromSeconds(item.Card.DurationSeconds)} | {item.Card.Owner.Name} | view {item.Card.Stat.View:N0}");
    }

    if (page.Items.Count == 0)
    {
        throw new InvalidOperationException("No video results.");
    }

    return page;
});

const long SpaceMid = 546195;
await Step($"Space profile mid {SpaceMid}", async () =>
{
    var profile = await client.Space.GetProfileAsync(SpaceMid, ct);
    Console.WriteLine($"  {profile.Name} LV{profile.Level}{(profile.IsSeniorMember ? " senior" : "")} | official {profile.OfficialKind?.ToString() ?? "-"} \"{Short(profile.OfficialTitle)}\" | vip {profile.VipLabel ?? "-"}");
    Console.WriteLine($"  sign \"{Short(profile.Signature)}\" | face {(profile.FaceUrl.Length > 0 ? "present" : "missing")} | deleted {profile.IsDeleted} banned {profile.IsBanned} notice {profile.Notice ?? "-"}");
    if (profile.Mid != SpaceMid || profile.Name.Length == 0)
    {
        throw new InvalidOperationException("Profile is missing its name or mid.");
    }

    return profile;
});

await Step($"Space user card mid {SpaceMid}", async () =>
{
    var card = await client.Space.GetUserCardAsync(SpaceMid, ct);
    Console.WriteLine($"  {card.Profile.Name} LV{card.Profile.Level} | following {card.Following:N0} follower {card.Follower:N0} likes {card.Likes:N0} videos {card.VideoCount:N0}");
    return card;
});

await Step($"Space relation stat mid {SpaceMid}", async () =>
{
    var stat = await client.Space.GetRelationStatAsync(SpaceMid, ct);
    Console.WriteLine($"  following {stat.Following:N0}, follower {stat.Follower:N0}");
    if (stat.Follower == 0)
    {
        throw new InvalidOperationException("Follower count is 0.");
    }

    return stat;
});

await Step($"Space up stat mid {SpaceMid}", async () =>
{
    var stat = await client.Space.GetUpStatAsync(SpaceMid, ct);
    Console.WriteLine(stat is null ? "  not reported (anonymous)" : $"  likes {stat.Likes:N0}, video views {stat.VideoViews?.ToString("N0") ?? "-"}");
    return stat ?? new SpaceUpStat(0, null);
});

foreach (var (order, page) in new[] { (SpaceVideoOrder.PubDate, 1), (SpaceVideoOrder.PubDate, 2), (SpaceVideoOrder.Click, 1), (SpaceVideoOrder.Favorite, 1) })
{
    await Step($"Space videos mid {SpaceMid} {order} page {page}", async () =>
    {
        SpaceVideoPage videos;
        try
        {
            videos = await client.Space.GetVideosAsync(SpaceMid, order, page, 30, ct);
        }
        catch (BiliApiException ex) when (order != SpaceVideoOrder.PubDate && (ex.IsRiskControl || ex.Code == BiliErrorCodes.TooFrequent))
        {
            // Only the newest-first order has an unsigned fallback; anonymous sessions are often refused the others.
            Console.WriteLine($"  WARN: refused by risk control ({ex.Code}); the page shows a retry for this order");
            return string.Empty;
        }

        Console.WriteLine($"  page {videos.Page} x {videos.PageSize}, {videos.TotalCount} uploads, {videos.Items.Count} on this page, last {videos.IsLast}");
        foreach (var item in videos.Items.Take(3))
        {
            Console.WriteLine($"  - {item.Card.Bvid} {Short(item.Card.Title)} | {TimeSpan.FromSeconds(item.Card.DurationSeconds)} | {item.Card.PublishedAt:yyyy-MM-dd} | view {(item.IsViewCountHidden ? "hidden" : item.Card.Stat.View.ToString("N0"))} dm {item.Card.Stat.Danmaku:N0}{(item.IsChargingOnly ? " charging" : "")}{(item.IsCooperation ? " union" : "")}");
        }

        if (videos.Items.Count == 0 || videos.TotalCount == 0)
        {
            throw new InvalidOperationException("No uploads returned.");
        }

        return (object)videos;
    });
}

await Step("Space profile of an unknown mid", async () =>
{
    try
    {
        var profile = await client.Space.GetProfileAsync(999_999_999_999, ct);
        Console.WriteLine($"  answered a profile: \"{profile.Name}\" deleted {profile.IsDeleted}");
    }
    catch (BiliApiException ex) when (ex.Code == BiliErrorCodes.NotFound || ex.Code == BiliErrorCodes.BadRequest)
    {
        Console.WriteLine($"  rejected as expected: {ex.Code} {ex.BiliMessage}");
    }

    return string.Empty;
});

await Step("Cover resize", async () =>
{
    var cover = target?.CoverUrl ?? detail?.CoverUrl ?? "https://i0.hdslb.com/bfs/archive/66b3142d55254e2ae8a6fbcd87a55c640c822bc4.jpg";
    var resized = BiliImageUrl.Resize(cover, 672, 378);
    using var response = await client.Http.GetAsync(resized, HttpCompletionOption.ResponseHeadersRead, ct);
    response.EnsureSuccessStatusCode();
    Console.WriteLine($"  {resized}");
    Console.WriteLine($"  HTTP {(int)response.StatusCode} {response.Content.Headers.ContentType} {response.Content.Headers.ContentLength} bytes, HTTP/{response.Version}");
    return resized;
});

failures += await DynamicChecks.RunAsync(client, ct);

Console.WriteLine();
Console.WriteLine(failures == 0 ? "ALL STEPS PASSED" : $"{failures} STEP(S) FAILED");
return failures == 0 ? 0 : 1;
