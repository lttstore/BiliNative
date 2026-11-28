using System.Buffers.Binary;
using BiliNative.Subtitles.Services;

namespace BiliNative.Subtitles.Audio;

/// <summary>One subsegment listed by a <c>sidx</c> box: its media time span and its bytes in the file.</summary>
internal readonly record struct SidxReference(double Start, double Duration, long Offset, long Size)
{
    public double End => Start + Duration;
}

/// <summary>Reads a single-level Segment Index box (ISO/IEC 14496-12 §8.16.3), as DASH SegmentBase streams carry.</summary>
internal static class SidxIndex
{
    private const uint SidxType = 0x73696478; // 'sidx'

    /// <param name="box">The box, header included.</param>
    /// <param name="boxOffset">Position of the box in the file; subsegment offsets count from the byte after it.</param>
    public static IReadOnlyList<SidxReference> Parse(ReadOnlySpan<byte> box, long boxOffset)
    {
        if (box.Length < 8)
        {
            throw Invalid("The segment index is shorter than a box header.");
        }

        long size = BinaryPrimitives.ReadUInt32BigEndian(box);
        var type = BinaryPrimitives.ReadUInt32BigEndian(box[4..]);
        var position = 8;
        if (size == 1)
        {
            if (box.Length < 16)
            {
                throw Invalid("The segment index has a truncated 64-bit size.");
            }

            size = (long)BinaryPrimitives.ReadUInt64BigEndian(box[8..]);
            position = 16;
        }

        if (type != SidxType)
        {
            throw Invalid("The index range does not hold a sidx box.");
        }

        if (size > box.Length || size < position + 12)
        {
            throw Invalid("The sidx box is truncated.");
        }

        var content = box[..(int)size];
        var version = content[position];
        position += 4 + 4; // version and flags, reference_ID
        var timescale = BinaryPrimitives.ReadUInt32BigEndian(content[position..]);
        position += 4;
        if (timescale == 0)
        {
            throw Invalid("The sidx box has a timescale of 0.");
        }

        ulong earliest;
        ulong firstOffset;
        if (version == 0)
        {
            Need(content, position, 8);
            earliest = BinaryPrimitives.ReadUInt32BigEndian(content[position..]);
            firstOffset = BinaryPrimitives.ReadUInt32BigEndian(content[(position + 4)..]);
            position += 8;
        }
        else
        {
            Need(content, position, 16);
            earliest = BinaryPrimitives.ReadUInt64BigEndian(content[position..]);
            firstOffset = BinaryPrimitives.ReadUInt64BigEndian(content[(position + 8)..]);
            position += 16;
        }

        Need(content, position, 4);
        var count = BinaryPrimitives.ReadUInt16BigEndian(content[(position + 2)..]);
        position += 4;
        Need(content, position, count * 12);

        var references = new List<SidxReference>(count);
        var offset = boxOffset + size + (long)firstOffset;
        var time = earliest;
        for (var i = 0; i < count; i++)
        {
            var reference = BinaryPrimitives.ReadUInt32BigEndian(content[position..]);
            var duration = BinaryPrimitives.ReadUInt32BigEndian(content[(position + 4)..]);
            position += 12;
            if ((reference & 0x80000000) != 0)
            {
                throw Invalid("Hierarchical segment indexes are not supported.");
            }

            var length = reference & 0x7FFFFFFF;
            references.Add(new SidxReference((double)time / timescale, (double)duration / timescale, offset, length));
            offset += length;
            time += duration;
        }

        return references;
    }

    private static void Need(ReadOnlySpan<byte> content, int position, int length)
    {
        if (content.Length - position < length)
        {
            throw Invalid("The sidx box is truncated.");
        }
    }

    private static SubtitleServiceException Invalid(string message) => new(ServiceErrorKind.InvalidResponse, message);
}
