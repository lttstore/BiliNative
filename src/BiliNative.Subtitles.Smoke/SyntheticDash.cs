using System.Buffers.Binary;
using System.Text;

namespace BiliNative.Subtitles.Smoke;

/// <summary>
/// Builds a DASH audio file laid out like Bilibili's: ftyp + moov, one sidx, then one moof + mdat per subsegment
/// (default-base-is-moof, tfdt version 1). Sample payloads are a byte pattern; nothing is decoded.
/// </summary>
internal sealed class SyntheticDash
{
    public const uint Timescale = 1000;
    public const uint SampleDuration = 20;
    public const int SamplesPerFragment = 100;
    public const int SampleSize = 100;

    public required byte[] File { get; init; }

    public required (long Start, long End) Initialization { get; init; }

    public required (long Start, long End) Index { get; init; }

    /// <summary>File offset of each fragment's moof.</summary>
    public required IReadOnlyList<long> FragmentOffsets { get; init; }

    public double FragmentSeconds => (double)SampleDuration * SamplesPerFragment / Timescale;

    /// <summary>Payload byte of sample <paramref name="sample"/> of fragment <paramref name="fragment"/>.</summary>
    public static byte Pattern(int fragment, int sample) => (byte)((fragment * 7 + sample) & 0xFF);

    public static SyntheticDash Create(int fragments)
    {
        var init = new BoxBuilder();
        init.Box("ftyp", b => b.Ascii("iso5").U32(1).Ascii("iso6").Ascii("mp41"));
        init.Box("moov", moov =>
        {
            moov.Full("mvhd", 0, 0, b => b.U32(0).U32(0).U32(Timescale).U32(0).U32(0x00010000).U16(0x0100).Zero(10).Matrix().Zero(24).U32(2));
            moov.Box("trak", trak =>
            {
                trak.Full("tkhd", 0, 3, b => b.U32(0).U32(0).U32(1).U32(0).U32(0).Zero(8).U16(0).U16(0).U16(0x0100).U16(0).Matrix().U32(0).U32(0));
                trak.Box("mdia", mdia =>
                {
                    mdia.Full("mdhd", 0, 0, b => b.U32(0).U32(0).U32(Timescale).U32(0).U16(0x55C4).U16(0));
                    mdia.Full("hdlr", 0, 0, b => b.U32(0).Ascii("soun").Zero(12).Ascii("SoundHandler").Zero(1));
                    mdia.Box("minf", minf =>
                    {
                        minf.Full("smhd", 0, 0, b => b.U16(0).U16(0));
                        minf.Box("dinf", dinf => dinf.Full("dref", 0, 0, b => b.U32(1).Full("url ", 0, 1, _ => { })));
                        minf.Box("stbl", stbl =>
                        {
                            stbl.Full("stsd", 0, 0, b => b.U32(1).Box("mp4a", e => e.Zero(6).U16(1).Zero(8).U16(2).U16(16).U16(0).U16(0).U32(48000u << 16)));
                            stbl.Full("stts", 0, 0, b => b.U32(0));
                            stbl.Full("stsc", 0, 0, b => b.U32(0));
                            stbl.Full("stsz", 0, 0, b => b.U32(0).U32(0));
                            stbl.Full("stco", 0, 0, b => b.U32(0));
                        });
                    });
                });
            });
            moov.Box("mvex", mvex => mvex.Full("trex", 0, 0, b => b.U32(1).U32(1).U32(0).U32(0).U32(0)));
        });
        var initBytes = init.ToArray();

        var fragmentBytes = new List<byte[]>();
        for (var f = 0; f < fragments; f++)
        {
            fragmentBytes.Add(Fragment(f));
        }

        var sidx = new BoxBuilder();
        sidx.Full("sidx", 0, 0, b =>
        {
            b.U32(1).U32(Timescale).U32(0).U32(0).U16(0).U16((ushort)fragments);
            foreach (var fragment in fragmentBytes)
            {
                b.U32((uint)fragment.Length).U32(SampleDuration * SamplesPerFragment).U32(0x90000000);
            }
        });
        var sidxBytes = sidx.ToArray();

        var file = new List<byte>(initBytes);
        file.AddRange(sidxBytes);
        var offsets = new List<long>();
        foreach (var fragment in fragmentBytes)
        {
            offsets.Add(file.Count);
            file.AddRange(fragment);
        }

        return new SyntheticDash
        {
            File = [.. file],
            Initialization = (0, initBytes.Length - 1),
            Index = (initBytes.Length, initBytes.Length + sidxBytes.Length - 1),
            FragmentOffsets = offsets,
        };
    }

    private static byte[] Fragment(int index)
    {
        var moof = new BoxBuilder();
        var dataOffsetPosition = 0;
        moof.Box("moof", m =>
        {
            m.Full("mfhd", 0, 0, b => b.U32((uint)index + 1));
            m.Box("traf", traf =>
            {
                traf.Full("tfhd", 0, 0x020000, b => b.U32(1));
                traf.Full("tfdt", 1, 0, b => b.U64((ulong)index * SampleDuration * SamplesPerFragment));
                traf.Full("trun", 0, 0x000301, b =>
                {
                    b.U32(SamplesPerFragment);
                    dataOffsetPosition = b.Length;
                    b.U32(0);
                    for (var s = 0; s < SamplesPerFragment; s++)
                    {
                        b.U32(SampleDuration).U32(SampleSize);
                    }
                });
            });
        });
        var moofBytes = moof.ToArray();

        // The trun data offset counts from the moof start to the first sample, past the 8-byte mdat header.
        var trunOffset = FindDataOffset(moofBytes);
        BinaryPrimitives.WriteUInt32BigEndian(moofBytes.AsSpan(trunOffset), (uint)moofBytes.Length + 8);

        var payload = new byte[SamplesPerFragment * SampleSize];
        for (var s = 0; s < SamplesPerFragment; s++)
        {
            payload.AsSpan(s * SampleSize, SampleSize).Fill(Pattern(index, s));
        }

        var mdat = new BoxBuilder();
        mdat.Box("mdat", b => b.Bytes(payload));
        return [.. moofBytes, .. mdat.ToArray()];
    }

    /// <summary>Position of the trun data_offset field: after the trun full-box header and the sample count.</summary>
    private static int FindDataOffset(byte[] moof)
    {
        var trun = Encoding.ASCII.GetBytes("trun");
        var index = moof.AsSpan().IndexOf(trun);
        return index + 4 + 4 + 4;
    }
}

/// <summary>Minimal big-endian ISO BMFF writer.</summary>
internal sealed class BoxBuilder
{
    private readonly List<byte> _bytes = [];

    public int Length => _bytes.Count;

    public byte[] ToArray() => [.. _bytes];

    public BoxBuilder Box(string type, Action<BoxBuilder> content)
    {
        var start = _bytes.Count;
        U32(0).Ascii(type);
        content(this);
        var size = _bytes.Count - start;
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buffer, (uint)size);
        for (var i = 0; i < 4; i++)
        {
            _bytes[start + i] = buffer[i];
        }

        return this;
    }

    public BoxBuilder Full(string type, byte version, uint flags, Action<BoxBuilder> content) =>
        Box(type, b =>
        {
            b.U32(((uint)version << 24) | flags);
            content(b);
        });

    public BoxBuilder U16(ushort value)
    {
        _bytes.Add((byte)(value >> 8));
        _bytes.Add((byte)value);
        return this;
    }

    public BoxBuilder U32(uint value)
    {
        for (var shift = 24; shift >= 0; shift -= 8)
        {
            _bytes.Add((byte)(value >> shift));
        }

        return this;
    }

    public BoxBuilder U64(ulong value)
    {
        for (var shift = 56; shift >= 0; shift -= 8)
        {
            _bytes.Add((byte)(value >> shift));
        }

        return this;
    }

    public BoxBuilder Ascii(string text)
    {
        _bytes.AddRange(Encoding.ASCII.GetBytes(text));
        return this;
    }

    public BoxBuilder Zero(int count)
    {
        _bytes.AddRange(new byte[count]);
        return this;
    }

    public BoxBuilder Bytes(byte[] data)
    {
        _bytes.AddRange(data);
        return this;
    }

    public BoxBuilder Matrix() => U32(0x00010000).U32(0).U32(0).U32(0).U32(0x00010000).U32(0).U32(0).U32(0).U32(0x40000000);
}
