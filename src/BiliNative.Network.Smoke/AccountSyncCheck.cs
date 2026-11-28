using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using BiliNative.Network;
using BiliNative.Network.Models;
using BiliNative.Network.Session;

/// <summary>
/// Checks with the app's saved login that the account actions reach the server, by reading every change back.
/// Without <c>--write</c> only the state of the test video is read. With it the check reports a watch position and,
/// when the video is not already liked, favorited or in the watch-later list, sets each of them and takes it back,
/// leaving those three as they were; the video stays in the watch history. Coins, following, danmaku and comments
/// are never sent. No account details are printed.
/// </summary>
internal static class AccountSyncCheck
{
    private const string DefaultVideo = "BV1x54y1e7zf";
    private const int ReadBackAttempts = 6;
    private static readonly TimeSpan ReadBackDelay = TimeSpan.FromSeconds(2);

    public static string DefaultSessionPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BiliNative", "session.bin");

    public static async Task<int> RunAsync(string sessionPath, string? video, bool write)
    {
        var bvid = video ?? DefaultVideo;
        var failures = 0;
        var identityStore = new ReadOnlyIdentityStore(new JsonFileDeviceIdentityStore());
        using var client = new BiliClient(new BiliClientOptions(), identityStore);
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var ct = cts.Token;

        void Check(string name, bool ok, string detail = "")
        {
            Console.WriteLine($"  [{(ok ? "OK" : "FAIL")}] {name}{(detail.Length > 0 ? " — " + detail : string.Empty)}");
            if (!ok)
            {
                failures++;
            }
        }

        async Task<T?> Try<T>(string name, Func<Task<T>> action)
        {
            try
            {
                return await action();
            }
            catch (BiliApiException ex)
            {
                Check(name, false, $"code {ex.Code} {ex.BiliMessage}");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                Check(name, false, ex.GetType().Name);
            }
            return default;
        }

        async Task<T> ReadBack<T>(Func<Task<T>> read, Func<T, bool> settled)
        {
            var value = await read();
            for (var i = 1; i < ReadBackAttempts && !settled(value); i++)
            {
                await Task.Delay(ReadBackDelay, ct);
                value = await read();
            }
            return value;
        }

        Console.WriteLine($"== Account sync check ({(write ? "write" : "read-only")}), video {bvid}");
        if (LoadCookies(sessionPath) is not { Count: > 0 } cookies)
        {
            Console.WriteLine("  no saved login found");
            return 1;
        }
        client.Session.ImportAuthCookies(cookies);
        var profile = await client.Account.GetProfileAsync(ct);
        Check("saved login accepted", profile is not null);
        if (profile is null)
        {
            return 1;
        }

        var detail = await client.Video.GetDetailAsync(bvid, ct);
        var cid = detail.Pages.FirstOrDefault()?.Cid ?? detail.Cid;
        Console.WriteLine($"  test video: {detail.Bvid} av{detail.Aid} cid {cid}, by {detail.Owner.Name}, {detail.Stat.View:N0} views, {detail.DurationSeconds}s");

        // Read-only state.
        var relation = await client.Interaction.GetRelationAsync(detail.Aid, ct);
        Console.WriteLine($"  relation: liked={relation.IsLiked} coins={relation.CoinCount} favorited={relation.IsFavorited} following={relation.IsFollowingOwner}");
        var followed = await client.Interaction.GetFollowedAsync([detail.Owner.Mid], ct);
        Check("follow state agrees between archive/relation and relation/relations", followed.Contains(detail.Owner.Mid) == relation.IsFollowingOwner);
        var folders = await client.Interaction.GetFavoriteFoldersAsync(profile.Mid, detail.Aid, ct);
        Check("favorite folders listed with a default folder", folders.Count(f => f.IsDefault) == 1);
        Check("favorite state agrees between archive/relation and folder list", folders.Any(f => f.ContainsVideo) == relation.IsFavorited);
        var inWatchLater = await FindInWatchLaterAsync(client, detail.Aid, ct);
        Console.WriteLine($"  in watch later: {inWatchLater is not null}");

        if (!write)
        {
            Console.WriteLine(failures == 0 ? "ACCOUNT SYNC CHECK PASSED" : $"{failures} CHECK(S) FAILED");
            return failures == 0 ? 0 : 1;
        }

        // Watch progress → history and resume position.
        Console.WriteLine();
        Console.WriteLine("== Watch progress");
        var progress = (int)Math.Clamp(detail.DurationSeconds / 3, 1, 600);
        foreach (var reported in new[] { progress, -1 })
        {
            await Try($"report progress {reported}", async () =>
            {
                await client.Interaction.ReportProgressAsync(detail.Aid, cid, reported, ct);
                return true;
            });
            var item = await ReadBack(() => FindInHistoryAsync(client, detail.Aid, ct), i => i?.ProgressSeconds == reported);
            Check($"history shows the video at {reported}", item?.ProgressSeconds == reported,
                item is null ? "not on the first history page" : $"history progress {item.ProgressSeconds}, cid {item.Cid}");
            var play = await client.Player.GetPlayUrlAsync(new PlayUrlRequest { Bvid = detail.Bvid, Cid = cid }, ct);
            Console.WriteLine($"  play url last_play_time={play.LastPlayTimeMilliseconds} ms, last_play_cid={play.LastPlayCid}");
        }

        // Like.
        Console.WriteLine();
        Console.WriteLine("== Like");
        if (relation.IsLiked)
        {
            Console.WriteLine("  already liked: skipped");
        }
        else
        {
            await Try("like", async () =>
            {
                await client.Interaction.SetLikeAsync(detail.Aid, true, ct);
                return true;
            });
            var liked = await ReadBack(() => client.Interaction.GetRelationAsync(detail.Aid, ct), r => r.IsLiked);
            Check("relation shows the like", liked.IsLiked);
            await Try("take the like back", async () =>
            {
                await client.Interaction.SetLikeAsync(detail.Aid, false, ct);
                return true;
            });
            var restored = await ReadBack(() => client.Interaction.GetRelationAsync(detail.Aid, ct), r => !r.IsLiked);
            Check("like restored to not liked", !restored.IsLiked);
        }

        // Favorite in the default folder.
        Console.WriteLine();
        Console.WriteLine("== Favorite");
        if (relation.IsFavorited || folders.FirstOrDefault(f => f.IsDefault) is not { } folder)
        {
            Console.WriteLine("  already favorited or no default folder: skipped");
        }
        else
        {
            await Try("add to the default folder", async () =>
            {
                await client.Interaction.UpdateFavoriteFoldersAsync(detail.Aid, [folder.Id], [], ct);
                return true;
            });
            var added = await ReadBack(() => client.Interaction.GetFavoriteFoldersAsync(profile.Mid, detail.Aid, ct), l => l.Any(f => f.Id == folder.Id && f.ContainsVideo));
            Check("default folder holds the video", added.Any(f => f.Id == folder.Id && f.ContainsVideo));
            var favoritedRelation = await client.Interaction.GetRelationAsync(detail.Aid, ct);
            Check("relation shows the favorite", favoritedRelation.IsFavorited);
            var listed = await client.Library.GetFavoritesAsync(folder.Id, 1, cancellationToken: ct);
            Check("folder contents list the video first", listed.Items.FirstOrDefault()?.Aid == detail.Aid);
            await Try("remove from the default folder", async () =>
            {
                await client.Interaction.UpdateFavoriteFoldersAsync(detail.Aid, [], [folder.Id], ct);
                return true;
            });
            var removed = await ReadBack(() => client.Interaction.GetFavoriteFoldersAsync(profile.Mid, detail.Aid, ct), l => !l.Any(f => f.ContainsVideo));
            Check("favorite restored to no folder", !removed.Any(f => f.ContainsVideo));
            var restoredRelation = await client.Interaction.GetRelationAsync(detail.Aid, ct);
            Check("relation shows no favorite", !restoredRelation.IsFavorited);
        }

        // Watch later.
        Console.WriteLine();
        Console.WriteLine("== Watch later");
        if (inWatchLater is not null)
        {
            Console.WriteLine("  already in watch later: skipped");
        }
        else
        {
            await Try("add to watch later", async () =>
            {
                await client.Account.AddWatchLaterAsync(detail.Aid, ct);
                return true;
            });
            var added = await ReadBack(() => FindInWatchLaterAsync(client, detail.Aid, ct), i => i is not null);
            Check("watch later lists the video", added is not null);
            try
            {
                await client.Account.AddWatchLaterAsync(detail.Aid, ct);
                Console.WriteLine("  adding again: accepted");
            }
            catch (BiliApiException ex)
            {
                Console.WriteLine($"  adding again: code {ex.Code} {ex.BiliMessage}");
            }
            await Try("remove from watch later", async () =>
            {
                await client.Account.RemoveWatchLaterAsync(detail.Aid, ct);
                return true;
            });
            var removed = await ReadBack(() => FindInWatchLaterAsync(client, detail.Aid, ct), i => i is null);
            Check("watch later restored without the video", removed is null);
            try
            {
                await client.Account.RemoveWatchLaterAsync(detail.Aid, ct);
                Console.WriteLine("  removing again: accepted");
            }
            catch (BiliApiException ex)
            {
                Console.WriteLine($"  removing again: code {ex.Code} {ex.BiliMessage}");
            }
        }

        Console.WriteLine();
        var final = await client.Interaction.GetRelationAsync(detail.Aid, ct);
        Check("like and favorite as found at the start", final.IsLiked == relation.IsLiked && final.IsFavorited == relation.IsFavorited);
        Check("watch later as found at the start", (await FindInWatchLaterAsync(client, detail.Aid, ct) is not null) == (inWatchLater is not null));
        Console.WriteLine(failures == 0 ? "ACCOUNT SYNC CHECK PASSED" : $"{failures} CHECK(S) FAILED");
        return failures == 0 ? 0 : 1;
    }

    private static async Task<HistoryItem?> FindInHistoryAsync(BiliClient client, long aid, CancellationToken ct)
    {
        var page = await client.Library.GetHistoryAsync(null, 20, ct);
        return page.Items.FirstOrDefault(i => i.Aid == aid);
    }

    private static async Task<WatchLaterItem?> FindInWatchLaterAsync(BiliClient client, long aid, CancellationToken ct)
    {
        for (var page = 1; page <= 50; page++)
        {
            var result = await client.Account.GetWatchLaterAsync(page, 20, ct);
            if (result.Items.FirstOrDefault(i => i.Aid == aid) is { } item)
            {
                return item;
            }
            if (result.Items.Count == 0 || page * 20 >= result.Count)
            {
                return null;
            }
        }
        return null;
    }

    /// <summary>Reads the login the app saved (DPAPI-protected, one tab-separated cookie per line); never writes it.</summary>
    private static List<AuthCookie>? LoadCookies(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }
        var text = Encoding.UTF8.GetString(Unprotect(File.ReadAllBytes(path)));
        var cookies = new List<AuthCookie>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split('\t');
            if (parts.Length == 3 && long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks))
            {
                cookies.Add(new AuthCookie(parts[0], parts[1], ticks == 0 ? null : new DateTime(ticks, DateTimeKind.Utc)));
            }
        }
        return cookies;
    }

    private static byte[] Unprotect(byte[] data)
    {
        var handle = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            var input = new DataBlob { Size = data.Length, Data = handle.AddrOfPinnedObject() };
            if (!CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out var output))
            {
                throw new InvalidOperationException($"DPAPI failed: {Marshal.GetLastWin32Error()}");
            }
            try
            {
                var result = new byte[output.Size];
                Marshal.Copy(output.Data, result, 0, output.Size);
                return result;
            }
            finally
            {
                LocalFree(output.Data);
            }
        }
        finally
        {
            handle.Free();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob dataIn, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr handle);

    /// <summary>Uses the app's device identity without saving changes to it.</summary>
    private sealed class ReadOnlyIdentityStore(IDeviceIdentityStore inner) : IDeviceIdentityStore
    {
        public ValueTask<DeviceIdentity?> LoadAsync(CancellationToken cancellationToken = default) => inner.LoadAsync(cancellationToken);

        public ValueTask SaveAsync(DeviceIdentity identity, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }
}
