using BiliNative.App.Services;

namespace BiliNative.App.Player;

/// <summary>An entry of the 选集 lists: a part of the opened video, or a video of its collection.</summary>
/// <param name="Index">0-based position in the list.</param>
/// <param name="Label">Where the entry stands: 「P3」 for a part, 「第 3 集」 for a video of a collection, with its section.</param>
/// <param name="Cid">The part to play; for a video of a collection its first part.</param>
public sealed record EpisodeEntry(int Index, string Title, string Label, string? Cover, int DurationSeconds, string Bvid, long Cid)
{
    /// <summary>1-based position, as numbered in the list.</summary>
    public string Number => (Index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// What the 选集 lists offer for the opened video: the videos of the collection it belongs to, or else its parts
/// when it has more than one.
/// </summary>
public sealed class EpisodeList
{
    private EpisodeList(string title, bool isSeason, IReadOnlyList<EpisodeEntry> entries)
    {
        Title = title;
        IsSeason = isSeason;
        Entries = entries;
    }

    /// <summary>「合集 · 名称」 for a collection, 「视频选集」 for the parts of a video.</summary>
    public string Title { get; }

    /// <summary>The entries are the videos of a collection rather than the parts of one video.</summary>
    public bool IsSeason { get; }

    public IReadOnlyList<EpisodeEntry> Entries { get; }

    /// <summary>The list for <paramref name="detail"/>; null for a single video outside any collection.</summary>
    public static EpisodeList? From(VideoDetail detail)
    {
        if (detail.Season is { } season)
        {
            var entries = new List<EpisodeEntry>();
            foreach (var section in season.Sections)
            {
                foreach (var episode in section.Episodes)
                {
                    var number = entries.Count + 1;
                    var label = string.IsNullOrEmpty(section.Title) ? $"第 {number} 集" : $"第 {number} 集 · {section.Title}";
                    entries.Add(new EpisodeEntry(entries.Count, episode.Title, label, episode.Cover, episode.DurationSeconds, episode.Bvid, episode.Cid));
                }
            }
            // The opened video is in the collection; a list that does not name it cannot say where it stands.
            if (entries.Any(e => e.Bvid == detail.Bvid))
            {
                return new EpisodeList(string.IsNullOrEmpty(season.Title) ? "合集" : $"合集 · {season.Title}", true, entries);
            }
        }
        if (detail.Parts.Count > 1)
        {
            var entries = detail.Parts
                .Select((part, index) => new EpisodeEntry(
                    index,
                    string.IsNullOrWhiteSpace(part.Title) ? detail.Title : part.Title,
                    $"P{part.Page}",
                    part.Cover ?? detail.Cover,
                    part.DurationSeconds,
                    detail.Bvid,
                    part.Cid))
                .ToList();
            return new EpisodeList("视频选集", false, entries);
        }
        return null;
    }

    /// <summary>Position of the video <paramref name="bvid"/> (a collection) or of its part <paramref name="cid"/> (parts); -1 when not listed.</summary>
    public int IndexOf(string? bvid, long cid)
    {
        foreach (var entry in Entries)
        {
            if (IsSeason ? entry.Bvid == bvid : entry.Bvid == bvid && entry.Cid == cid)
            {
                return entry.Index;
            }
        }
        return -1;
    }

    /// <summary>Whether <paramref name="other"/> lists the same entries in the same order.</summary>
    public bool HasSameEntries(EpisodeList? other) =>
        other is not null && other.IsSeason == IsSeason && other.Entries.Count == Entries.Count
        && other.Entries.Zip(Entries).All(pair => pair.First == pair.Second);

    /// <summary>
    /// What opens <paramref name="entry"/>. A part is asked for on purpose and plays from where it was left; a video
    /// of the collection goes on in the part the account last watched.
    /// </summary>
    public PlayerLaunchRequest RequestFor(EpisodeEntry entry, VideoDetail? detail) => IsSeason
        ? new PlayerLaunchRequest(entry.Bvid, entry.Cid, entry.Title, entry.Cover)
        : new PlayerLaunchRequest(entry.Bvid, entry.Cid, detail?.Title, detail?.Cover) { KeepPart = true };
}
