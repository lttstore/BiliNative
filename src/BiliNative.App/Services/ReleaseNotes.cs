namespace BiliNative.App.Services;

/// <summary>One titled group of entries in a release's notes; the title is empty for entries before any heading.</summary>
public sealed record ReleaseNoteSection(string Title, IReadOnlyList<string> Items);

/// <summary>
/// A release's notes, read from the Markdown passed to <c>vpk pack --releaseNotes</c>: <c>##</c> headings start
/// sections and each list item or paragraph line is an entry. The section titled <see cref="HighlightsTitle"/>
/// holds what the update prompt shows first; without one, the prompt shows the first few entries.
/// </summary>
public sealed class ReleaseNotes
{
    public const string HighlightsTitle = "重要更新";
    private const int FallbackHighlights = 3;

    private ReleaseNotes(IReadOnlyList<string> highlights, bool highlightsMarked, IReadOnlyList<ReleaseNoteSection> sections, bool hasMore)
    {
        Highlights = highlights;
        HighlightsMarked = highlightsMarked;
        Sections = sections;
        HasMore = hasMore;
    }

    public IReadOnlyList<string> Highlights { get; }

    /// <summary>The highlights come from the notes' own <see cref="HighlightsTitle"/> section rather than the first entries.</summary>
    public bool HighlightsMarked { get; }

    /// <summary>Every section other than the highlights.</summary>
    public IReadOnlyList<ReleaseNoteSection> Sections { get; }

    /// <summary>The sections hold entries beyond the highlights.</summary>
    public bool HasMore { get; }

    public static ReleaseNotes Parse(string? markdown)
    {
        var sections = new List<(string Title, List<string> Items)>();
        (string Title, List<string> Items)? current = null;
        foreach (var raw in (markdown ?? "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }
            if (line.StartsWith('#'))
            {
                current = (line.TrimStart('#').Trim(), []);
                sections.Add(current.Value);
                continue;
            }
            if (current is null)
            {
                current = ("", []);
                sections.Add(current.Value);
            }
            current.Value.Items.Add(StripListMarker(line));
        }

        var highlightSection = sections.FirstOrDefault(s => s.Title == HighlightsTitle);
        var rest = sections
            .Where(s => s.Title != HighlightsTitle && s.Items.Count > 0)
            .Select(s => new ReleaseNoteSection(s.Title, s.Items))
            .ToList();
        if (highlightSection.Items is { Count: > 0 } highlights)
        {
            return new ReleaseNotes(highlights, true, rest, rest.Count > 0);
        }

        var all = rest.SelectMany(s => s.Items).ToList();
        return new ReleaseNotes(all.Take(FallbackHighlights).ToList(), false, rest, all.Count > FallbackHighlights);
    }

    private static string StripListMarker(string line)
    {
        if (line.Length > 1 && line[0] is '-' or '*' or '+' && line[1] == ' ')
        {
            return line[2..].Trim();
        }
        var dot = line.IndexOf(". ", StringComparison.Ordinal);
        if (dot > 0 && line[..dot].All(char.IsAsciiDigit))
        {
            return line[(dot + 2)..].Trim();
        }
        return line;
    }
}
