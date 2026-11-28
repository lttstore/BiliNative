using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace BiliNative.Network.Live;

/// <summary>Operation of a message stream packet.</summary>
public enum LiveOperation
{
    Heartbeat = 2,

    /// <summary>Answer to a heartbeat; the body is the room popularity as a big-endian 32-bit integer.</summary>
    HeartbeatReply = 3,

    /// <summary>A notification; the body is a JSON object with a <c>cmd</c> field.</summary>
    Message = 5,

    Auth = 7,

    /// <summary>Answer to the authentication packet; the body is <c>{"code":0}</c> on success.</summary>
    AuthReply = 8,
}

/// <summary>Body encoding of a packet (the header's protocol version).</summary>
public enum LiveProtocolVersion
{
    /// <summary>Plain JSON.</summary>
    Json = 0,

    /// <summary>Plain body of heartbeats, their replies and authentication.</summary>
    Plain = 1,

    /// <summary>The body is a zlib stream of further packets.</summary>
    Zlib = 2,

    /// <summary>The body is a brotli stream of further packets.</summary>
    Brotli = 3,
}

/// <summary>A decoded packet whose body is not compressed.</summary>
public sealed record LivePacket(LiveOperation Operation, LiveProtocolVersion Version, int Sequence, byte[] Body)
{
    /// <summary>Body as UTF-8 text.</summary>
    public string BodyText => Encoding.UTF8.GetString(Body);

    /// <summary>Popularity carried by a <see cref="LiveOperation.HeartbeatReply"/>; null for other packets.</summary>
    public long? Popularity => Operation == LiveOperation.HeartbeatReply && Body.Length >= 4
        ? BinaryPrimitives.ReadUInt32BigEndian(Body)
        : null;
}

/// <summary>
/// Packet framing of the live message stream. Every packet starts with a 16-byte big-endian header: total length
/// (uint32, header included), header length (uint16, always 16), protocol version (uint16), operation (uint32) and
/// sequence (uint32). A compressed packet (version 2 zlib, 3 brotli) carries further packets in its body.
/// </summary>
public static class LivePacketCodec
{
    public const int HeaderLength = 16;

    /// <summary>Largest packet accepted; decompressed batches are well below this.</summary>
    private const int MaxPacketLength = 16 * 1024 * 1024;

    /// <summary>Builds one packet.</summary>
    public static byte[] Encode(LiveOperation operation, ReadOnlySpan<byte> body, LiveProtocolVersion version = LiveProtocolVersion.Plain, int sequence = 1)
    {
        var packet = new byte[HeaderLength + body.Length];
        var span = packet.AsSpan();
        BinaryPrimitives.WriteUInt32BigEndian(span, (uint)packet.Length);
        BinaryPrimitives.WriteUInt16BigEndian(span[4..], HeaderLength);
        BinaryPrimitives.WriteUInt16BigEndian(span[6..], (ushort)version);
        BinaryPrimitives.WriteUInt32BigEndian(span[8..], (uint)operation);
        BinaryPrimitives.WriteUInt32BigEndian(span[12..], (uint)sequence);
        body.CopyTo(span[HeaderLength..]);
        return packet;
    }

    /// <summary>Builds one packet with a UTF-8 text body.</summary>
    public static byte[] Encode(LiveOperation operation, string body, LiveProtocolVersion version = LiveProtocolVersion.Plain, int sequence = 1)
        => Encode(operation, Encoding.UTF8.GetBytes(body), version, sequence);

    /// <summary>
    /// Splits a WebSocket message into its packets, decompressing zlib and brotli batches, in order.
    /// </summary>
    /// <exception cref="FormatException">A header is truncated or inconsistent, or a batch does not decompress.</exception>
    public static IReadOnlyList<LivePacket> Decode(ReadOnlySpan<byte> data)
    {
        var packets = new List<LivePacket>();
        DecodeInto(data, packets, depth: 0);
        return packets;
    }

    private static void DecodeInto(ReadOnlySpan<byte> data, List<LivePacket> packets, int depth)
    {
        var offset = 0;
        while (offset < data.Length)
        {
            var rest = data[offset..];
            if (rest.Length < HeaderLength)
            {
                throw new FormatException($"Truncated packet header ({rest.Length} bytes).");
            }

            var length = BinaryPrimitives.ReadUInt32BigEndian(rest);
            var headerLength = BinaryPrimitives.ReadUInt16BigEndian(rest[4..]);
            var version = (LiveProtocolVersion)BinaryPrimitives.ReadUInt16BigEndian(rest[6..]);
            var operation = (LiveOperation)BinaryPrimitives.ReadUInt32BigEndian(rest[8..]);
            var sequence = (int)BinaryPrimitives.ReadUInt32BigEndian(rest[12..]);
            if (headerLength < HeaderLength || length < headerLength || length > rest.Length || length > MaxPacketLength)
            {
                throw new FormatException($"Inconsistent packet header (length {length}, header {headerLength}, {rest.Length} bytes left).");
            }

            var body = rest[headerLength..(int)length];
            switch (version)
            {
                case LiveProtocolVersion.Zlib when depth == 0:
                    DecodeInto(Inflate(body, brotli: false), packets, depth + 1);
                    break;
                case LiveProtocolVersion.Brotli when depth == 0:
                    DecodeInto(Inflate(body, brotli: true), packets, depth + 1);
                    break;
                case LiveProtocolVersion.Zlib or LiveProtocolVersion.Brotli:
                    throw new FormatException("Nested compressed batch.");
                default:
                    packets.Add(new LivePacket(operation, version, sequence, body.ToArray()));
                    break;
            }

            offset += (int)length;
        }
    }

    private static byte[] Inflate(ReadOnlySpan<byte> body, bool brotli)
    {
        try
        {
            using var input = new MemoryStream(body.ToArray(), writable: false);
            using Stream decoder = brotli
                ? new BrotliStream(input, CompressionMode.Decompress)
                : new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            decoder.CopyTo(output);
            return output.ToArray();
        }
        catch (InvalidDataException ex)
        {
            throw new FormatException($"Corrupt {(brotli ? "brotli" : "zlib")} batch.", ex);
        }
    }
}
