namespace BiliNative.Subtitles;

/// <summary>
/// The subtitle lines of one media item, filled in blocks by any source (speech recognition by time window, or a
/// complete subtitle file as a single block) and read by the renderer. Thread-safe.
/// </summary>
public sealed class SubtitleTrack
{
    private readonly Lock _lock = new();
    private readonly SortedDictionary<int, Block> _blocks = [];
    private SubtitleLine[] _lines = [];

    /// <summary>Raised on the writing thread after lines are added or translated.</summary>
    public event Action? Changed;

    /// <summary>All lines ordered by start time.</summary>
    public IReadOnlyList<SubtitleLine> Lines
    {
        get
        {
            lock (_lock)
            {
                return _lines;
            }
        }
    }

    public bool HasBlock(int block)
    {
        lock (_lock)
        {
            return _blocks.ContainsKey(block);
        }
    }

    /// <summary>Replaces the cues of <paramref name="block"/>; translations of that block are dropped.</summary>
    public void SetCues(int block, IReadOnlyList<SubtitleCue> cues)
    {
        lock (_lock)
        {
            _blocks[block] = new Block(cues, null);
            Rebuild();
        }

        Changed?.Invoke();
    }

    /// <summary>Attaches translations to the cues of <paramref name="block"/>, one per cue in order.</summary>
    public void SetTranslations(int block, IReadOnlyList<string> translations)
    {
        lock (_lock)
        {
            if (!_blocks.TryGetValue(block, out var existing) || existing.Cues.Count != translations.Count)
            {
                return;
            }

            _blocks[block] = existing with { Translations = translations };
            Rebuild();
        }

        Changed?.Invoke();
    }

    public void Clear()
    {
        lock (_lock)
        {
            _blocks.Clear();
            _lines = [];
        }

        Changed?.Invoke();
    }

    /// <summary>Lines shown at <paramref name="seconds"/>, earliest first.</summary>
    public IReadOnlyList<SubtitleLine> At(double seconds)
    {
        var lines = Lines;
        List<SubtitleLine>? active = null;
        var index = FirstCandidate(lines, seconds);
        for (var i = index; i < lines.Count && lines[i].Start <= seconds; i++)
        {
            if (lines[i].End > seconds)
            {
                (active ??= []).Add(lines[i]);
            }
        }

        return active ?? (IReadOnlyList<SubtitleLine>)[];
    }

    /// <summary>
    /// Index from which lines may still be on screen at <paramref name="seconds"/>: past every line that starts after
    /// it (binary search on start), back over the lines that started at most <see cref="MaxLineSeconds"/> before.
    /// </summary>
    private static int FirstCandidate(IReadOnlyList<SubtitleLine> lines, double seconds)
    {
        int low = 0, high = lines.Count;
        while (low < high)
        {
            var mid = (low + high) / 2;
            if (lines[mid].Start <= seconds)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }

        var index = low;
        while (index > 0 && lines[index - 1].Start > seconds - MaxLineSeconds)
        {
            index--;
        }

        return index;
    }

    /// <summary>Longest a line can stay on screen and still be found.</summary>
    private const double MaxLineSeconds = 60;

    private void Rebuild()
    {
        var lines = new List<SubtitleLine>();
        foreach (var block in _blocks.Values)
        {
            for (var i = 0; i < block.Cues.Count; i++)
            {
                var cue = block.Cues[i];
                lines.Add(new SubtitleLine(cue.Start, cue.End, cue.Text, block.Translations?[i]));
            }
        }

        lines.Sort((a, b) => a.Start.CompareTo(b.Start));
        _lines = [.. lines];
    }

    private sealed record Block(IReadOnlyList<SubtitleCue> Cues, IReadOnlyList<string>? Translations);
}
