using BiliNative.Network;
using BiliNative.Network.Models;

/// <summary>
/// Read-only checks of the dynamic API. The feed belongs to the account, so only counts per type and mapping problems
/// are printed: no text, names, ids or links.
/// </summary>
internal static class DynamicChecks
{
    // A long-standing public account, used for the anonymous space feed check.
    private const long PublicSpaceMid = 2;

    public static async Task<int> RunAsync(BiliClient client, CancellationToken ct)
    {
        var failures = 0;

        if (!client.Session.IsAuthenticated)
        {
            await RunAnonymousAsync();
            return failures;
        }

        var all = new List<DynamicItem>();
        var firstAuthor = 0L;
        await Check("Following feed 综合, 4 pages", async () =>
        {
            string? offset = null;
            var ids = new HashSet<string>();
            for (var page = 0; page < 4; page++)
            {
                var result = await client.Dynamic.GetFeedAsync(DynamicFeedType.All, offset, cancellationToken: ct);
                Console.WriteLine($"  page {page + 1}: {result.Items.Count} dynamics, has more: {result.HasMore}, offset: {(result.Offset is null ? "none" : "present")}");
                var repeated = result.Items.Count(item => !ids.Add(item.Id));
                if (repeated > 0)
                {
                    Console.WriteLine($"  {repeated} dynamics repeated from earlier pages");
                }
                all.AddRange(result.Items);
                if (!result.HasMore || result.Offset is null)
                {
                    break;
                }
                offset = result.Offset;
            }
            if (all.Count == 0)
            {
                throw new InvalidOperationException("The feed returned no dynamics.");
            }
            firstAuthor = all.FirstOrDefault(item => item.Author.Mid > 0)?.Author.Mid ?? 0;
            Validate(all);
        });

        await Check("Following feed 视频", async () =>
        {
            var page = await client.Dynamic.GetFeedAsync(DynamicFeedType.Video, cancellationToken: ct);
            var videos = page.Items.Count(item => item.Content is DynamicVideoContent);
            Console.WriteLine($"  {page.Items.Count} dynamics, {videos} with a playable video, has more: {page.HasMore}");
            Validate(page.Items);
            if (page.Items.Count > 0 && videos == 0)
            {
                throw new InvalidOperationException("The video feed mapped no video.");
            }
            var next = page.Offset is null ? null : await client.Dynamic.GetFeedAsync(DynamicFeedType.Video, page.Offset, cancellationToken: ct);
            Console.WriteLine($"  next page: {(next is null ? "not requested" : $"{next.Items.Count} dynamics")}");
        });

        await Check("Following feed of one uploader (host_mid)", async () =>
        {
            if (firstAuthor == 0)
            {
                throw new InvalidOperationException("No uploader to filter by.");
            }
            var page = await client.Dynamic.GetFeedAsync(DynamicFeedType.All, hostMid: firstAuthor, cancellationToken: ct);
            var foreign = page.Items.Count(item => item.Author.Mid != firstAuthor);
            Console.WriteLine($"  {page.Items.Count} dynamics, {foreign} by another author");
            Validate(page.Items);
            if (foreign > 0)
            {
                throw new InvalidOperationException("The filtered feed holds dynamics of other authors.");
            }
        });

        await Check("Space feed of a followed uploader", async () =>
        {
            if (firstAuthor == 0)
            {
                throw new InvalidOperationException("No uploader to look up.");
            }
            var page = await client.Dynamic.GetSpaceFeedAsync(firstAuthor, cancellationToken: ct);
            Console.WriteLine($"  {page.Items.Count} dynamics, pinned: {page.Items.Count(item => item.IsPinned)}, has more: {page.HasMore}");
            Validate(page.Items);
            if (page.Offset is not null)
            {
                var next = await client.Dynamic.GetSpaceFeedAsync(firstAuthor, page.Offset, ct);
                Console.WriteLine($"  next page: {next.Items.Count} dynamics");
            }
        });

        await Check("Dynamic portal", async () =>
        {
            var portal = await client.Dynamic.GetPortalAsync(ct);
            Console.WriteLine($"  {portal.Ups.Count} uploaders ({portal.Ups.Count(up => up.HasUpdate)} with updates), {portal.LiveUsers.Count} live rooms of {portal.LiveCount}");
            var broken = portal.Ups.Count(up => up.Name.Length == 0 || up.FaceUrl.Length == 0)
                + portal.LiveUsers.Count(user => user.RoomId <= 0 || user.Url.Length == 0);
            if (broken > 0)
            {
                throw new InvalidOperationException($"{broken} portal entries lack a name, avatar or room.");
            }
        });

        // Drops the login from this client only; the saved file stays as it is.
        client.Session.ClearAuthCookies();
        await Check("Space feed of the same uploader while anonymous (WBI + dm_img)", async () =>
        {
            if (firstAuthor == 0)
            {
                throw new InvalidOperationException("No uploader to look up.");
            }
            try
            {
                var page = await client.Dynamic.GetSpaceFeedAsync(firstAuthor, cancellationToken: ct);
                Console.WriteLine($"  {page.Items.Count} dynamics, has more: {page.HasMore}");
                Validate(page.Items);
            }
            catch (BiliApiException ex) when (ex.IsRiskControl)
            {
                Console.WriteLine($"  risk control answered {ex.Code}; not counted as a failure");
            }
        });

        return failures;

        async Task RunAnonymousAsync()
        {
            await Check("Dynamic feed while anonymous (expects -101)", async () =>
            {
                try
                {
                    await client.Dynamic.GetFeedAsync(DynamicFeedType.All, cancellationToken: ct);
                }
                catch (BiliApiException ex) when (ex.Code == BiliErrorCodes.NotLoggedIn)
                {
                    Console.WriteLine("  answered -101 as expected");
                    return;
                }
                throw new InvalidOperationException("The feed answered without a login.");
            });

            await Check("Space feed of a public account while anonymous", async () =>
            {
                try
                {
                    var page = await client.Dynamic.GetSpaceFeedAsync(PublicSpaceMid, cancellationToken: ct);
                    Console.WriteLine($"  {page.Items.Count} dynamics, has more: {page.HasMore}");
                    Validate(page.Items);
                }
                catch (BiliApiException ex) when (ex.IsRiskControl)
                {
                    // The anonymous space feed is subject to risk control checks the web client cannot always pass either.
                    Console.WriteLine($"  risk control answered {ex.Code}; not counted as a failure");
                }
            });
        }

        async Task Check(string name, Func<Task> action)
        {
            Console.WriteLine();
            Console.WriteLine($"== {name}");
            try
            {
                await action();
            }
            catch (Exception ex)
            {
                failures++;
                Console.WriteLine($"  FAILED: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    /// <summary>Prints the type statistics of <paramref name="items"/> and throws when any of them maps incompletely.</summary>
    private static void Validate(IReadOnlyList<DynamicItem> items)
    {
        var originals = items.Select(item => item.Original).OfType<DynamicItem>().ToList();
        Console.WriteLine($"  types       : {Histogram(items.Select(item => item.TypeName))}");
        Console.WriteLine($"  kinds       : {Histogram(items.Select(item => item.Kind.ToString()))}");
        Console.WriteLine($"  content     : {Histogram(items.Select(item => item.Content?.GetType().Name ?? "none"))}");
        if (originals.Count > 0)
        {
            Console.WriteLine($"  forwarded   : {Histogram(originals.Select(item => $"{item.Kind}/{item.Content?.GetType().Name ?? "none"}"))}");
        }
        var nodes = items.Concat(originals).SelectMany(item => item.Text?.Nodes ?? []).ToList();
        Console.WriteLine($"  text nodes  : {Histogram(nodes.Select(node => node.Kind.ToString()))}");
        var attachments = items.Concat(originals).Select(item => item.Attachment).OfType<DynamicAttachment>().ToList();
        if (attachments.Count > 0)
        {
            Console.WriteLine($"  attachments : {Histogram(attachments.Select(attachment => attachment.Kind.ToString()))}");
        }
        Console.WriteLine($"  with topic  : {items.Count(item => item.Topic is not null)}, titled: {items.Concat(originals).Count(item => item.Title is not null)}, truncated text: {items.Concat(originals).Count(item => item.Text?.IsTruncated == true)}");

        var problems = new List<string>();
        foreach (var item in items)
        {
            Inspect(item, problems, isOriginal: false);
            if (item.Original is { } original)
            {
                Inspect(original, problems, isOriginal: true);
            }
        }
        if (problems.Count > 0)
        {
            throw new InvalidOperationException($"{problems.Count} mapping problem(s): {Histogram(problems)}");
        }
        Console.WriteLine("  every dynamic mapped");
    }

    private static void Inspect(DynamicItem item, List<string> problems, bool isOriginal)
    {
        var kind = item.Kind.ToString();
        if (item.Kind != DynamicKind.Unavailable)
        {
            if (item.Id.Length == 0)
            {
                problems.Add($"{kind}: no id");
            }
            if (item.Author.Name.Length == 0 || item.Author.FaceUrl.Length == 0)
            {
                problems.Add($"{kind}: author incomplete");
            }
            if (!isOriginal && item.Author.PublishText.Length == 0)
            {
                problems.Add($"{kind}: no publish time");
            }
        }
        switch (item.Kind)
        {
            case DynamicKind.Forward when item.Original is null:
                problems.Add("Forward: no original");
                break;
            case DynamicKind.Video or DynamicKind.UgcSeason when item.Content is not DynamicVideoContent:
                problems.Add($"{kind}: no video");
                break;
            case DynamicKind.Live when item.Content is not DynamicLiveContent:
                problems.Add("Live: no room");
                break;
            case DynamicKind.Pgc when item.Content is not DynamicPgcContent:
                problems.Add("Pgc: no episode");
                break;
            case DynamicKind.Draw when item.Content is not DynamicPicturesContent && item.Text is null:
                problems.Add("Draw: neither pictures nor text");
                break;
            case DynamicKind.Word when item.Text is null:
                problems.Add("Word: no text");
                break;
            case DynamicKind.Other when item.Content is null && item.Text is null:
                problems.Add($"Other ({item.TypeName}): nothing to show");
                break;
        }
        if (item.Content is DynamicVideoContent video && (video.Title.Length == 0 || video.CoverUrl.Length == 0))
        {
            problems.Add($"{kind}: video title or cover missing");
        }
        if (item.Content is DynamicPicturesContent pictures && pictures.Pictures.Any(picture => picture.Width <= 0 || picture.Height <= 0))
        {
            problems.Add($"{kind}: picture size missing");
        }
        foreach (var node in item.Text?.Nodes ?? [])
        {
            if (node.Kind == DynamicTextNodeKind.Emoji && node.EmojiUrl is null)
            {
                problems.Add("Emoji node: no image");
            }
            if (node.Kind is DynamicTextNodeKind.Topic or DynamicTextNodeKind.Link && node.Url is null)
            {
                problems.Add($"{node.Kind} node: no link");
            }
        }
    }

    private static string Histogram(IEnumerable<string> values)
    {
        var groups = values.GroupBy(value => value).OrderByDescending(group => group.Count()).ToList();
        return groups.Count == 0 ? "-" : string.Join(", ", groups.Select(group => $"{group.Key} {group.Count()}"));
    }
}
