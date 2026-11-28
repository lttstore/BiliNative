using System.Text;

namespace BiliNative.Subtitles.Recognition;

/// <summary>A recognised word with its times in seconds.</summary>
internal readonly record struct TimedWord(double Start, double End, string Text);

/// <summary>
/// Groups word timestamps into subtitle lines. A line ends after sentence punctuation or before a pause, and is
/// split before it grows past <see cref="MaxWidth"/> (about 20 CJK or 42 Latin characters) or <see cref="MaxDuration"/>;
/// an overlong line is cut at its last clause punctuation when that leaves a reasonable first part.
/// </summary>
internal static class WordLines
{
    /// <summary>Widest line: 42 Latin characters of 20 units each, or 20 CJK characters of 42 units each.</summary>
    public const int MaxWidth = 42 * 20;

    private const int NarrowWidth = 20;

    private const int WideWidth = 42;

    /// <summary>Longest time a line stays on screen, in seconds.</summary>
    public const double MaxDuration = 6;

    /// <summary>Silence between two words, in seconds, that ends a line.</summary>
    public const double PauseThreshold = 0.7;

    private const string SentenceEnds = "。！？!?…;；.";
    private const string ClauseEnds = ",，、:：";
    private const string Closers = "\"'”’」』）)]】》";
    private const string NoSpaceBefore = ",.!?;:%)]}…，。！？；：、”’」』）】》";

    public static IReadOnlyList<(double Start, double End, string Text)> Group(IEnumerable<TimedWord> words)
    {
        var lines = new List<(double, double, string)>();
        var current = new List<TimedWord>();
        foreach (var raw in words)
        {
            var text = raw.Text?.Trim();
            if (string.IsNullOrEmpty(text) || double.IsNaN(raw.Start) || double.IsNaN(raw.End))
            {
                continue;
            }

            var word = new TimedWord(raw.Start, Math.Max(raw.Start, raw.End), text);
            if (current.Count > 0 && word.Start - current[^1].End >= PauseThreshold)
            {
                Emit(current, current.Count, lines);
            }

            while (current.Count > 0 && Overflows(current, word))
            {
                Emit(current, BreakPoint(current), lines);
            }

            current.Add(word);
            if (EndsWith(word.Text, SentenceEnds))
            {
                Emit(current, current.Count, lines);
            }
        }

        Emit(current, current.Count, lines);
        return lines;
    }

    /// <summary>Words joined as they read: spaced between Latin words, unspaced next to CJK text and before punctuation.</summary>
    public static string Join(IEnumerable<TimedWord> words)
    {
        var builder = new StringBuilder();
        foreach (var word in words)
        {
            if (builder.Length > 0 && !TranscriptText.IsCjk(builder[^1]) && !TranscriptText.IsCjk(word.Text[0]) &&
                !NoSpaceBefore.Contains(word.Text[0]))
            {
                builder.Append(' ');
            }

            builder.Append(word.Text);
        }

        return builder.ToString();
    }

    /// <summary>Display width in the units of <see cref="MaxWidth"/>.</summary>
    public static int Width(string text)
    {
        var width = 0;
        foreach (var c in text)
        {
            width += IsWide(c) ? WideWidth : NarrowWidth;
        }

        return width;
    }

    private static bool Overflows(List<TimedWord> current, TimedWord next) =>
        next.End - current[0].Start > MaxDuration || Width(Join([.. current, next])) > MaxWidth;

    /// <summary>How many words of an overlong line to emit: up to its last clause punctuation if that keeps a third of a line, else all.</summary>
    private static int BreakPoint(List<TimedWord> current)
    {
        for (var i = current.Count - 1; i > 0; i--)
        {
            if (EndsWith(current[i - 1].Text, ClauseEnds) && Width(Join(current.Take(i))) >= MaxWidth / 3)
            {
                return i;
            }
        }

        return current.Count;
    }

    private static void Emit(List<TimedWord> current, int count, List<(double, double, string)> lines)
    {
        if (count == 0)
        {
            return;
        }

        var taken = current.GetRange(0, count);
        lines.Add((taken[0].Start, taken[^1].End, Join(taken)));
        current.RemoveRange(0, count);
    }

    /// <summary>Whether the text ends with one of <paramref name="marks"/>, ignoring closing quotes and brackets.</summary>
    private static bool EndsWith(string text, string marks)
    {
        var end = text.Length - 1;
        while (end > 0 && Closers.Contains(text[end]))
        {
            end--;
        }

        return marks.Contains(text[end]);
    }

    /// <summary>CJK text and Hangul, which take a full cell; Hangul is still written with spaces between words.</summary>
    private static bool IsWide(char c) => TranscriptText.IsCjk(c) || c is >= '가' and <= '힯' or >= 'ᄀ' and <= 'ᇿ';
}
