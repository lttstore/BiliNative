using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using BiliNative.Network.Models;

namespace BiliNative.Network.Internal;

/// <summary>
/// Reads <c>.webmask</c> files (big-endian throughout): a 16-byte header ("MASK", version 1, codec id 2 in the
/// first byte of the next word, segment count), then per segment its start time in milliseconds and its byte offset
/// as 64-bit integers, then the segments, each one gzip stream. A segment unpacks to frames of a 32-bit length L,
/// a 64-bit time in milliseconds and L bytes of an SVG <c>data:</c> URI in base64.
/// </summary>
internal static class WebMaskFormat
{
    public const int HeaderLength = 16;
    public const int TableEntryLength = 16;

    private const int Version = 1;
    private const byte CodecId = 2;
    private const int FrameHeaderLength = 12;
    private const string SvgDataPrefix = "data:image/svg+xml;base64,";

    /// <summary>Number of segments the header announces.</summary>
    public static int ReadSegmentCount(ReadOnlySpan<byte> header)
    {
        if (header.Length < HeaderLength || !header[..4].SequenceEqual("MASK"u8))
        {
            throw new FormatException("Not a webmask file.");
        }
        if (BinaryPrimitives.ReadInt32BigEndian(header[4..]) != Version || header[8] != CodecId)
        {
            throw new FormatException("Unsupported webmask version or codec.");
        }
        var count = BinaryPrimitives.ReadInt32BigEndian(header[12..]);
        if (count is < 0 or > 100_000)
        {
            throw new FormatException("Invalid webmask segment count.");
        }
        return count;
    }

    /// <summary>Segment table from the <paramref name="count"/> entries that follow the header.</summary>
    public static List<DanmakuMaskSegment> ReadSegments(ReadOnlySpan<byte> table, int count, long fileLength)
    {
        if (table.Length < count * TableEntryLength)
        {
            throw new FormatException("Truncated webmask segment table.");
        }
        var starts = new long[count];
        var offsets = new long[count];
        for (var i = 0; i < count; i++)
        {
            starts[i] = BinaryPrimitives.ReadInt64BigEndian(table[(i * TableEntryLength)..]);
            offsets[i] = BinaryPrimitives.ReadInt64BigEndian(table[((i * TableEntryLength) + 8)..]);
        }
        var segments = new List<DanmakuMaskSegment>(count);
        for (var i = 0; i < count; i++)
        {
            var end = i + 1 < count ? offsets[i + 1] : fileLength;
            if (offsets[i] < HeaderLength + (count * TableEntryLength) || end <= offsets[i] || end > fileLength || starts[i] < 0)
            {
                throw new FormatException("Invalid webmask segment table.");
            }
            segments.Add(new DanmakuMaskSegment(starts[i], offsets[i], end - offsets[i]));
        }
        return segments;
    }

    /// <summary>The frames of one segment, from its compressed bytes.</summary>
    public static List<DanmakuMaskFrame> ReadFrames(ReadOnlySpan<byte> compressed)
    {
        byte[] data;
        try
        {
            using var input = new MemoryStream(compressed.ToArray());
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            gzip.CopyTo(output);
            data = output.ToArray();
        }
        catch (InvalidDataException ex)
        {
            throw new FormatException("Corrupt webmask segment.", ex);
        }

        var frames = new List<DanmakuMaskFrame>();
        var span = data.AsSpan();
        var position = 0;
        while (position < span.Length)
        {
            if (span.Length - position < FrameHeaderLength)
            {
                throw new FormatException("Truncated webmask frame.");
            }
            var length = BinaryPrimitives.ReadUInt32BigEndian(span[position..]);
            var time = BinaryPrimitives.ReadInt64BigEndian(span[(position + 4)..]);
            position += FrameHeaderLength;
            if (length > span.Length - position)
            {
                throw new FormatException("Truncated webmask frame.");
            }
            var uri = Encoding.ASCII.GetString(span.Slice(position, (int)length)).Trim();
            position += (int)length;
            frames.Add(new DanmakuMaskFrame(time, DecodeSvg(uri)));
        }
        return frames;
    }

    private static string DecodeSvg(string uri)
    {
        if (!uri.StartsWith(SvgDataPrefix, StringComparison.Ordinal))
        {
            throw new FormatException("Webmask frame is not an SVG data URI.");
        }
        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(uri[SvgDataPrefix.Length..]));
        }
        catch (FormatException ex)
        {
            throw new FormatException("Webmask frame has invalid base64.", ex);
        }
    }
}
