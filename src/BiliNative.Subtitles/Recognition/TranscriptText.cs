using System.Text;

namespace BiliNative.Subtitles.Recognition;

/// <summary>Clean-up shared by the recognizers.</summary>
internal static class TranscriptText
{
    /// <summary>
    /// Trims the text and removes the single spaces some services put between Chinese or Japanese characters
    /// (tokens are space-separated); spaces next to Latin text are kept.
    /// </summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var trimmed = text.Trim();
        var builder = new StringBuilder(trimmed.Length);
        for (var i = 0; i < trimmed.Length; i++)
        {
            var c = trimmed[i];
            if (c == ' ' && i > 0 && i + 1 < trimmed.Length && IsCjk(trimmed[i - 1]) && IsCjk(trimmed[i + 1]))
            {
                continue;
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    /// <summary>CJK ideographs, kana and full-width punctuation.</summary>
    internal static bool IsCjk(char c) =>
        c is >= '　' and <= 'ヿ' or >= '㐀' and <= '䶿' or >= '一' and <= '鿿' or >= '＀' and <= '￯';

    /// <summary>Converts transcribed segments to cues: drops empty ones and orders them, keeping times inside the clip.</summary>
    public static IReadOnlyList<SubtitleCue> ToCues(IEnumerable<(double Start, double End, string? Text)> segments, double clipDuration)
    {
        var cues = new List<SubtitleCue>();
        foreach (var (start, end, raw) in segments)
        {
            var text = Normalize(raw);
            if (text.Length == 0 || double.IsNaN(start) || double.IsNaN(end))
            {
                continue;
            }

            var from = Math.Max(0, start);
            var to = Math.Max(from, end);
            if (clipDuration > 0)
            {
                from = Math.Min(from, clipDuration);
                to = Math.Min(to, clipDuration + 1);
            }

            if (to - from < 0.2)
            {
                to = from + 0.2;
            }

            cues.Add(new SubtitleCue(from, to, text));
        }

        cues.Sort((a, b) => a.Start.CompareTo(b.Start));
        return cues;
    }
}
