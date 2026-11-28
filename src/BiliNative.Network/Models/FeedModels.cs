namespace BiliNative.Network.Models;

/// <summary>
/// Caller-owned paging state of the web home recommend feed. Pass the same instance to consecutive
/// <see cref="Apis.HomeFeedApi.GetRecommendAsync"/> calls to scroll; call <see cref="Reset"/> for a pull-to-refresh.
/// Not thread-safe: use one cursor per feed view and do not issue concurrent requests with it.
/// </summary>
public sealed class HomeFeedCursor
{
    private readonly HashSet<long> _seenAids = [];

    /// <summary>Items per request (web default 12, server maximum 30).</summary>
    public int PageSize { get; set; } = 12;

    /// <summary>Video columns per row in the layout (<c>y_num</c>); the web sends 4 or 5 depending on width.</summary>
    public int Columns { get; set; } = 4;

    /// <summary>Viewport size reported as <c>screen</c>.</summary>
    public int ScreenWidth { get; set; } = 1920;

    public int ScreenHeight { get; set; } = 1080;

    /// <summary>Page index of the current refresh round (<c>fresh_idx</c> / <c>fresh_idx_1h</c>), starts at 1.</summary>
    public int FreshIndex { get; private set; } = 1;

    /// <summary>Total requests issued with this cursor (<c>brush</c>); survives <see cref="Reset"/> so refreshes yield new content.</summary>
    public int Brush { get; private set; } = 1;

    /// <summary>Row number of the next fetch (<c>fetch_row</c>), starts at 1.</summary>
    public int FetchRow { get; private set; } = 1;

    /// <summary>Items shown by the previous page (<c>last_showlist</c>).</summary>
    public string LastShowList { get; private set; } = string.Empty;

    /// <summary>Number of distinct videos returned so far in this refresh round.</summary>
    public int SeenCount => _seenAids.Count;

    /// <summary>Starts a new refresh round (pull-to-refresh). <see cref="Brush"/> keeps counting.</summary>
    public void Reset()
    {
        FreshIndex = 1;
        FetchRow = 1;
        LastShowList = string.Empty;
        _seenAids.Clear();
    }

    /// <summary>Returns false when the aid was already returned in this round (used to drop duplicates).</summary>
    internal bool MarkSeen(long aid) => _seenAids.Add(aid);

    internal void Advance(int returnedCount, string lastShowList)
    {
        var columns = Math.Max(1, Columns);
        FetchRow += Math.Max(1, (returnedCount + columns - 1) / columns);
        FreshIndex++;
        Brush++;
        LastShowList = lastShowList;
    }
}

/// <summary>
/// Caller-owned paging state of the 精选 stream (<see cref="Apis.HomeFeedApi.GetSelectedAsync"/>). Call
/// <see cref="Reset"/> to start a new round. Not thread-safe: do not issue concurrent requests with one cursor.
/// </summary>
public sealed class SelectedFeedCursor
{
    /// <summary><c>fresh_type</c> of the first request, of a request after <see cref="Reset"/>, and of the following ones.</summary>
    private const int FreshTypeInit = 0;
    private const int FreshTypeRefresh = 3;
    private const int FreshTypeLoadMore = 4;

    private readonly HashSet<long> _seenAids = [];
    private bool _refreshed;

    /// <summary>Items per request; the desktop client asks for 10.</summary>
    public int PageSize { get; set; } = 10;

    /// <summary>Page index of the current round (<c>fresh_idx</c>), starts at 1.</summary>
    public int PageIndex { get; private set; } = 1;

    /// <summary><c>fresh_type</c> of the next request: 0 for the first page, 3 after a refresh, 4 for further pages.</summary>
    public int FreshType => PageIndex > 1 ? FreshTypeLoadMore : _refreshed ? FreshTypeRefresh : FreshTypeInit;

    /// <summary>Starts a new round, as the client's refresh does.</summary>
    public void Reset()
    {
        PageIndex = 1;
        _refreshed = true;
        _seenAids.Clear();
    }

    internal bool MarkSeen(long aid) => _seenAids.Add(aid);

    internal void Advance() => PageIndex++;
}

/// <summary>One page of the home recommend feed.</summary>
/// <param name="Items">Playable videos, ads and non-video entries removed, duplicates of earlier pages dropped.</param>
/// <param name="RawItemCount">Number of entries the server returned before filtering.</param>
public sealed record HomeFeedPage(IReadOnlyList<VideoCard> Items, int RawItemCount);
