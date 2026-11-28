namespace BiliNative.Network.Models;

/// <summary>What the web player needs to know about a part beyond its streams (<c>/x/player/wbi/v2</c>).</summary>
public sealed record PlayerInfo
{
    /// <summary>The part's danmaku mask (智能防挡弹幕); null when the part has none.</summary>
    public DanmakuMaskSource? DanmakuMask { get; init; }

    /// <summary>The chapters the uploader divided the part into, by start time; empty when it has none.</summary>
    public IReadOnlyList<VideoChapter> Chapters { get; init; } = [];
}

/// <summary>One chapter of a part (<c>view_points</c>).</summary>
/// <param name="StartSeconds">Where the chapter begins.</param>
/// <param name="EndSeconds">Where it ends, which is where the next one begins when there is no gap.</param>
/// <param name="ImageUrl">A frame of the chapter; null when none is given.</param>
public sealed record VideoChapter(double StartSeconds, double EndSeconds, string Title, string? ImageUrl)
{
    /// <summary>
    /// Puts chapters in order and leaves out those that cannot be shown on a seek bar: without a length, starting
    /// before the video does, or reaching into the chapter before them.
    /// </summary>
    public static IReadOnlyList<VideoChapter> Normalize(IEnumerable<VideoChapter> chapters)
    {
        var result = new List<VideoChapter>();
        foreach (var chapter in chapters.OrderBy(c => c.StartSeconds))
        {
            if (chapter.StartSeconds >= 0 && chapter.EndSeconds > chapter.StartSeconds &&
                (result.Count == 0 || chapter.StartSeconds >= result[^1].EndSeconds))
            {
                result.Add(chapter);
            }
        }
        return result;
    }

    /// <summary>Index of the chapter that covers <paramref name="seconds"/>; -1 when none does.</summary>
    public static int IndexAt(IReadOnlyList<VideoChapter> chapters, double seconds)
    {
        for (var i = 0; i < chapters.Count; i++)
        {
            if (seconds >= chapters[i].StartSeconds && seconds < chapters[i].EndSeconds)
            {
                return i;
            }
        }
        return -1;
    }
}
