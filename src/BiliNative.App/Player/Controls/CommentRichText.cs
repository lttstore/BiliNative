using BiliNative.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace BiliNative.App.Player.Controls;

/// <summary>Turns a comment body into inlines: plain text runs, <c>[name]</c> emotes as images and the reply prefix.</summary>
internal static class CommentRichText
{
    private const double EmoteSize = 20;
    private const double LargeEmoteSize = 50;

    private const string ReplyPrefix = "回复 @";
    private const string ReplyPrefixEnd = " :";

    private static readonly Dictionary<string, BitmapImage> s_bitmaps = [];

    /// <summary>Whether <paramref name="message"/> starts with "回复 @name :", the form the API uses for a reply to another reply.</summary>
    public static bool HasReplyPrefix(string message) => ReplyPrefixLength(message) > 0;

    /// <summary>
    /// Appends <paramref name="message"/> to <paramref name="inlines"/>. Only keys present in
    /// <paramref name="emotes"/> become images; other bracketed text stays as it is.
    /// </summary>
    /// <param name="mentionBrush">Colour of the "@name" in a reply prefix.</param>
    public static void Append(InlineCollection inlines, string message, IReadOnlyList<CommentEmoteImage> emotes, Brush mentionBrush)
    {
        message = message.Replace("\r", string.Empty, StringComparison.Ordinal);
        var rest = message.AsSpan();

        var prefixLength = ReplyPrefixLength(message);
        if (prefixLength > 0)
        {
            var end = prefixLength - ReplyPrefixEnd.Length;
            inlines.Add(new Run { Text = ReplyPrefix[..^1] });
            inlines.Add(new Run { Text = rest[(ReplyPrefix.Length - 1)..end].ToString(), Foreground = mentionBrush });
            inlines.Add(new Run { Text = ReplyPrefixEnd });
            rest = rest[prefixLength..];
        }

        var lookup = emotes.Count == 0 ? null : emotes.GroupBy(e => e.Text).ToDictionary(g => g.Key, g => g.First());
        var text = rest.ToString();
        var start = 0;
        var index = 0;
        while (lookup is not null && index < text.Length)
        {
            var open = text.IndexOf('[', index);
            if (open < 0)
            {
                break;
            }
            var close = text.IndexOf(']', open + 1);
            if (close < 0)
            {
                break;
            }
            if (lookup.TryGetValue(text.Substring(open, close - open + 1), out var emote))
            {
                AppendText(inlines, text[start..open]);
                inlines.Add(new InlineUIContainer { Child = CreateEmote(emote) });
                start = index = close + 1;
            }
            else
            {
                index = open + 1;
            }
        }
        AppendText(inlines, text[start..]);
    }

    /// <summary>Length of the leading "回复 @name :", or 0 without one.</summary>
    private static int ReplyPrefixLength(string message)
    {
        if (!message.StartsWith(ReplyPrefix, StringComparison.Ordinal))
        {
            return 0;
        }
        var end = message.IndexOf(ReplyPrefixEnd, StringComparison.Ordinal);
        return end > ReplyPrefix.Length ? end + ReplyPrefixEnd.Length : 0;
    }

    private static void AppendText(InlineCollection inlines, string text)
    {
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0)
            {
                inlines.Add(new LineBreak());
            }
            if (lines[i].Length > 0)
            {
                inlines.Add(new Run { Text = lines[i] });
            }
        }
    }

    private static Image CreateEmote(CommentEmoteImage emote)
    {
        var size = emote.IsLarge ? LargeEmoteSize : EmoteSize;
        var key = emote.ImageUrl + "|" + size;
        if (!s_bitmaps.TryGetValue(key, out var bitmap) && Uri.TryCreate(emote.ImageUrl, UriKind.Absolute, out var uri))
        {
            bitmap = new BitmapImage
            {
                DecodePixelType = DecodePixelType.Logical,
                DecodePixelWidth = (int)size,
                UriSource = uri,
            };
            s_bitmaps[key] = bitmap;
        }

        return new Image
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            Source = bitmap,
            // The image bottom sits on the text baseline; the negative margin lowers it to the descender line.
            Margin = new Thickness(1, 0, 1, -3),
        };
    }
}
