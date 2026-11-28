namespace BiliNative.Subtitles;

/// <summary>One subtitle line on the media timeline, in seconds.</summary>
public sealed record SubtitleCue(double Start, double End, string Text);

/// <summary>A cue as displayed: the recognised text and, once available, its translation.</summary>
public sealed record SubtitleLine(double Start, double End, string Original, string? Translation);
