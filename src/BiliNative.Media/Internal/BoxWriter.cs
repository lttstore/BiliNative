using System.Buffers.Binary;

namespace BiliNative.Media.Internal;

/// <summary>Growable big-endian buffer for building boxes; nested boxes get their 32-bit size patched on close.</summary>
internal sealed class BoxWriter
{
    private readonly Stack<int> _open = new();
    private byte[] _buffer;

    public BoxWriter(int capacity = 4096) => _buffer = new byte[Math.Max(capacity, 64)];

    public int Length { get; private set; }

    public ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, Length);

    public byte[] ToArray() => WrittenSpan.ToArray();

    public void StartBox(uint type)
    {
        _open.Push(Length);
        WriteUInt32(0);
        WriteUInt32(type);
    }

    public void StartFullBox(uint type, byte version, uint flags)
    {
        StartBox(type);
        WriteUInt32(((uint)version << 24) | (flags & 0xFFFFFF));
    }

    public void EndBox()
    {
        var start = _open.Pop();
        var size = Length - start;
        BinaryPrimitives.WriteUInt32BigEndian(_buffer.AsSpan(start), (uint)size);
    }

    /// <summary>Overwrites four already written bytes at <paramref name="position"/>.</summary>
    public void PatchUInt32(int position, uint value) => BinaryPrimitives.WriteUInt32BigEndian(_buffer.AsSpan(position, 4), value);

    public void WriteByte(byte value) => Reserve(1)[0] = value;

    public void WriteUInt16(ushort value) => BinaryPrimitives.WriteUInt16BigEndian(Reserve(2), value);

    public void WriteInt16(short value) => BinaryPrimitives.WriteInt16BigEndian(Reserve(2), value);

    public void WriteUInt32(uint value) => BinaryPrimitives.WriteUInt32BigEndian(Reserve(4), value);

    public void WriteInt32(int value) => BinaryPrimitives.WriteInt32BigEndian(Reserve(4), value);

    public void WriteUInt64(ulong value) => BinaryPrimitives.WriteUInt64BigEndian(Reserve(8), value);

    public void WriteInt64(long value) => BinaryPrimitives.WriteInt64BigEndian(Reserve(8), value);

    public void WriteBytes(ReadOnlySpan<byte> bytes) => bytes.CopyTo(Reserve(bytes.Length));

    public void WriteZeros(int count) => Reserve(count).Clear();

    private Span<byte> Reserve(int count)
    {
        if (Length + count > _buffer.Length)
        {
            var capacity = Math.Max(_buffer.Length * 2, Length + count);
            Array.Resize(ref _buffer, capacity);
        }

        var span = _buffer.AsSpan(Length, count);
        Length += count;
        return span;
    }
}
