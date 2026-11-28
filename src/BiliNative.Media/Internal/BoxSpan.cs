using System.Buffers.Binary;

namespace BiliNative.Media.Internal;

/// <summary>A box inside an in-memory buffer; offsets are relative to that buffer.</summary>
internal readonly record struct BoxSpan(uint Type, int Start, int ContentStart, int End)
{
    public int Length => End - Start;

    public int ContentLength => End - ContentStart;

    /// <summary>Iterates the child boxes found between <paramref name="start"/> and <paramref name="end"/>.</summary>
    public static List<BoxSpan> Children(byte[] buffer, int start, int end)
    {
        var boxes = new List<BoxSpan>();
        var position = start;
        while (position < end)
        {
            if (end - position < 8)
            {
                // Trailing padding shorter than a box header (some muxers zero-pad containers).
                break;
            }

            var size = (long)BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(position));
            var type = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(position + 4));
            var header = 8;
            if (size == 1)
            {
                if (end - position < 16)
                {
                    throw new MediaFormatException($"Box '{FourCC.ToString(type)}' has a truncated 64-bit size.");
                }

                size = (long)BinaryPrimitives.ReadUInt64BigEndian(buffer.AsSpan(position + 8));
                header = 16;
            }
            else if (size == 0)
            {
                size = end - position;
            }

            if (type == FourCC.Uuid)
            {
                header += 16;
            }

            if (size < header || size > end - position)
            {
                throw new MediaFormatException($"Box '{FourCC.ToString(type)}' at byte {position} has an invalid size {size}.");
            }

            boxes.Add(new BoxSpan(type, position, position + header, position + (int)size));
            position += (int)size;
        }

        return boxes;
    }

    public static List<BoxSpan> Children(byte[] buffer, BoxSpan parent, int skip = 0) =>
        Children(buffer, parent.ContentStart + skip, parent.End);

    public static BoxSpan? Find(List<BoxSpan> boxes, uint type)
    {
        foreach (var box in boxes)
        {
            if (box.Type == type)
            {
                return box;
            }
        }

        return null;
    }

    public byte[] Copy(byte[] buffer) => buffer.AsSpan(Start, Length).ToArray();
}

/// <summary>Bounds-checked big-endian reader over a box's content.</summary>
internal ref struct BoxContentReader
{
    private readonly ReadOnlySpan<byte> _data;
    private readonly uint _type;

    public BoxContentReader(byte[] buffer, BoxSpan box)
    {
        _data = buffer.AsSpan(box.ContentStart, box.ContentLength);
        _type = box.Type;
        Position = 0;
    }

    public int Position { get; private set; }

    public readonly int Remaining => _data.Length - Position;

    public byte ReadByte() => Take(1)[0];

    public ushort ReadUInt16() => BinaryPrimitives.ReadUInt16BigEndian(Take(2));

    public uint ReadUInt32() => BinaryPrimitives.ReadUInt32BigEndian(Take(4));

    public int ReadInt32() => BinaryPrimitives.ReadInt32BigEndian(Take(4));

    public ulong ReadUInt64() => BinaryPrimitives.ReadUInt64BigEndian(Take(8));

    public long ReadInt64() => BinaryPrimitives.ReadInt64BigEndian(Take(8));

    /// <summary>Reads the version byte and 24-bit flags of a full box.</summary>
    public (byte Version, uint Flags) ReadFullBoxHeader()
    {
        var value = ReadUInt32();
        return ((byte)(value >> 24), value & 0xFFFFFF);
    }

    public ReadOnlySpan<byte> ReadBytes(int count) => Take(count);

    public void Skip(int count) => Take(count);

    private ReadOnlySpan<byte> Take(int count)
    {
        if (count < 0 || count > Remaining)
        {
            throw new MediaFormatException($"Box '{FourCC.ToString(_type)}' is shorter than its fields require.");
        }

        var span = _data.Slice(Position, count);
        Position += count;
        return span;
    }
}
