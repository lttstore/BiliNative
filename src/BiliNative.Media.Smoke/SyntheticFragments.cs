using System.Buffers.Binary;
using BiliNative.Media.Internal;

namespace BiliNative.Media.Smoke;

/// <summary>
/// Re-fragments real DASH inputs with fragment layouts Bilibili does not use, so the remuxer's handling of the other
/// ISO/IEC 14496-12 fragment rules can be checked against the same samples.
/// </summary>
internal static class SyntheticFragments
{
    private const uint TfhdBaseDataOffset = 0x01;
    private const uint TfhdDefaultSampleDuration = 0x08;
    private const uint TfhdDefaultSampleFlags = 0x20;
    private const uint TfhdDefaultBaseIsMoof = 0x20000;
    private const uint TrunDataOffset = 0x01;
    private const uint TrunFirstSampleFlags = 0x04;
    private const uint TrunDuration = 0x100;
    private const uint TrunSize = 0x200;
    private const uint TrunCompositionOffset = 0x800;
    private const uint SyncFlags = 0x02000000;
    private const uint NonSyncFlags = 0x01010000;

    /// <summary>
    /// Audio: edit list removed, tfdt version 1 starting at <paramref name="startTime"/>, default-base-is-moof with a
    /// default duration in tfhd, two truns per traf (the second without data-offset) and 64-bit mdat headers.
    /// </summary>
    public static void WriteAudioVariant(string sourcePath, string outputPath, ulong startTime)
    {
        var source = FragmentedMp4Reader.Read(sourcePath, CancellationToken.None);
        var (ftyp, moov) = ReadInit(sourcePath);
        var edts = FindPath(moov, FourCC.Trak, FourCC.Edts);
        if (edts is { } e)
        {
            BinaryPrimitives.WriteUInt32BigEndian(moov.AsSpan(e.Start + 4), FourCC.Parse("free"));
        }

        using var input = File.OpenRead(sourcePath);
        using var output = File.Create(outputPath);
        output.Write(ftyp);
        output.Write(moov);

        var samples = source.Samples;
        ulong decodeTime = startTime;
        uint sequence = 1;
        for (var first = 0; first < samples.Count; first += 47)
        {
            var count = Math.Min(47, samples.Count - first);
            var half = (count + 1) / 2;
            var writer = new BoxWriter();
            writer.StartBox(FourCC.Moof);
            WriteMfhd(writer, sequence++);
            writer.StartBox(FourCC.Traf);
            writer.StartFullBox(FourCC.Tfhd, 0, TfhdDefaultBaseIsMoof | TfhdDefaultSampleDuration);
            writer.WriteUInt32(source.TrackId);
            writer.WriteUInt32(samples[first].Duration);
            writer.EndBox();
            writer.StartFullBox(FourCC.Tfdt, 1, 0);
            writer.WriteUInt64(decodeTime);
            writer.EndBox();

            writer.StartFullBox(FourCC.Trun, 0, TrunDataOffset | TrunDuration | TrunSize);
            writer.WriteUInt32((uint)half);
            var dataOffsetPosition = writer.Length;
            writer.WriteInt32(0);
            for (var i = first; i < first + half; i++)
            {
                writer.WriteUInt32(samples[i].Duration);
                writer.WriteUInt32((uint)samples[i].Size);
            }

            writer.EndBox();

            // The second run leaves durations to the tfhd default when they all match it.
            var uniform = samples.Skip(first + half).Take(count - half).All(x => x.Duration == samples[first].Duration);
            writer.StartFullBox(FourCC.Trun, 0, TrunSize | (uniform ? 0 : TrunDuration));
            writer.WriteUInt32((uint)(count - half));
            for (var i = first + half; i < first + count; i++)
            {
                if (!uniform)
                {
                    writer.WriteUInt32(samples[i].Duration);
                }

                writer.WriteUInt32((uint)samples[i].Size);
            }

            writer.EndBox();
            writer.EndBox();
            writer.EndBox();
            writer.PatchUInt32(dataOffsetPosition, (uint)(writer.Length + 16));
            output.Write(writer.WrittenSpan);

            var payload = SampleBytes(input, samples, first, count);
            var mdat = new byte[16];
            BinaryPrimitives.WriteUInt32BigEndian(mdat, 1);
            BinaryPrimitives.WriteUInt32BigEndian(mdat.AsSpan(4), FourCC.Mdat);
            BinaryPrimitives.WriteUInt64BigEndian(mdat.AsSpan(8), (ulong)payload.Length + 16);
            output.Write(mdat);
            output.Write(payload);

            for (var i = first; i < first + count; i++)
            {
                decodeTime += samples[i].Duration;
            }
        }
    }

    /// <summary>
    /// Video: one fragment per GOP preceded by styp and free boxes; two trafs per moof, the first with an explicit
    /// base-data-offset, first-sample-flags and tfhd default flags, the second relying on the previous traf's data end;
    /// trun version 1 with signed composition offsets (shifted by the edit list's media time, which becomes 0).
    /// Returns the composition shift applied.
    /// </summary>
    public static int WriteVideoVariant(string sourcePath, string outputPath)
    {
        var source = FragmentedMp4Reader.Read(sourcePath, CancellationToken.None);
        var (ftyp, moov) = ReadInit(sourcePath);
        var shift = 0;
        if (FindPath(moov, FourCC.Trak, FourCC.Edts, FourCC.Elst) is { } elst)
        {
            var version = moov[elst.ContentStart];
            var mediaTimeOffset = elst.ContentStart + 8 + (version == 1 ? 8 : 4);
            shift = version == 1 ? (int)BinaryPrimitives.ReadInt64BigEndian(moov.AsSpan(mediaTimeOffset)) : BinaryPrimitives.ReadInt32BigEndian(moov.AsSpan(mediaTimeOffset));
            moov.AsSpan(mediaTimeOffset, version == 1 ? 8 : 4).Clear();
        }

        using var input = File.OpenRead(sourcePath);
        using var output = File.Create(outputPath);
        output.Write(ftyp);
        output.Write(moov);

        var samples = source.Samples;
        var gops = new List<int>();
        for (var i = 0; i < samples.Count; i++)
        {
            if (i == 0 || samples[i].IsSync)
            {
                gops.Add(i);
            }
        }

        gops.Add(samples.Count);
        ulong decodeTime = source.FirstDecodeTime;
        uint sequence = 1;
        for (var g = 0; g + 1 < gops.Count; g++)
        {
            var first = gops[g];
            var count = gops[g + 1] - first;
            var half = (count + 1) / 2;

            var styp = new BoxWriter();
            styp.StartBox(FourCC.Styp);
            styp.WriteUInt32(FourCC.Parse("msdh"));
            styp.WriteUInt32(0);
            styp.WriteUInt32(FourCC.Parse("msdh"));
            styp.EndBox();
            styp.StartBox(FourCC.Parse("free"));
            styp.WriteZeros(5);
            styp.EndBox();
            output.Write(styp.WrittenSpan);

            var moofStart = output.Position;
            var writer = new BoxWriter();
            writer.StartBox(FourCC.Moof);
            WriteMfhd(writer, sequence++);

            writer.StartBox(FourCC.Traf);
            writer.StartFullBox(FourCC.Tfhd, 0, TfhdBaseDataOffset | TfhdDefaultSampleFlags);
            writer.WriteUInt32(source.TrackId);
            var basePosition = writer.Length;
            writer.WriteUInt64(0);
            writer.WriteUInt32(NonSyncFlags);
            writer.EndBox();
            writer.StartFullBox(FourCC.Tfdt, 0, 0);
            writer.WriteUInt32((uint)decodeTime);
            writer.EndBox();
            writer.StartFullBox(FourCC.Trun, 1, TrunDataOffset | TrunFirstSampleFlags | TrunDuration | TrunSize | TrunCompositionOffset);
            writer.WriteUInt32((uint)half);
            writer.WriteInt32(0);
            writer.WriteUInt32(samples[first].IsSync ? SyncFlags : NonSyncFlags);
            WriteSamples(writer, samples, first, half, shift);
            writer.EndBox();
            writer.EndBox();

            var secondDecodeTime = decodeTime;
            for (var i = first; i < first + half; i++)
            {
                secondDecodeTime += samples[i].Duration;
            }

            if (count > half)
            {
                writer.StartBox(FourCC.Traf);
                writer.StartFullBox(FourCC.Tfhd, 0, TfhdDefaultSampleFlags);
                writer.WriteUInt32(source.TrackId);
                writer.WriteUInt32(NonSyncFlags);
                writer.EndBox();
                writer.StartFullBox(FourCC.Tfdt, 0, 0);
                writer.WriteUInt32((uint)secondDecodeTime);
                writer.EndBox();
                writer.StartFullBox(FourCC.Trun, 1, TrunDuration | TrunSize | TrunCompositionOffset);
                writer.WriteUInt32((uint)(count - half));
                WriteSamples(writer, samples, first + half, count - half, shift);
                writer.EndBox();
                writer.EndBox();
            }

            writer.EndBox();
            var payloadStart = (ulong)(moofStart + writer.Length + 8);
            writer.PatchUInt32(basePosition, (uint)(payloadStart >> 32));
            writer.PatchUInt32(basePosition + 4, (uint)payloadStart);
            output.Write(writer.WrittenSpan);

            var payload = SampleBytes(input, samples, first, count);
            var mdat = new byte[8];
            BinaryPrimitives.WriteUInt32BigEndian(mdat, (uint)payload.Length + 8);
            BinaryPrimitives.WriteUInt32BigEndian(mdat.AsSpan(4), FourCC.Mdat);
            output.Write(mdat);
            output.Write(payload);

            for (var i = first; i < first + count; i++)
            {
                decodeTime += samples[i].Duration;
            }
        }

        return shift;
    }

    private static void WriteSamples(BoxWriter writer, List<SampleEntry> samples, int first, int count, int shift)
    {
        for (var i = first; i < first + count; i++)
        {
            writer.WriteUInt32(samples[i].Duration);
            writer.WriteUInt32((uint)samples[i].Size);
            writer.WriteInt32(samples[i].CompositionOffset - shift);
        }
    }

    private static void WriteMfhd(BoxWriter writer, uint sequence)
    {
        writer.StartFullBox(FourCC.Parse("mfhd"), 0, 0);
        writer.WriteUInt32(sequence);
        writer.EndBox();
    }

    private static byte[] SampleBytes(FileStream input, List<SampleEntry> samples, int first, int count)
    {
        var total = 0;
        for (var i = first; i < first + count; i++)
        {
            total += samples[i].Size;
        }

        var payload = new byte[total];
        var position = 0;
        for (var i = first; i < first + count; i++)
        {
            input.Position = samples[i].Offset;
            input.ReadExactly(payload, position, samples[i].Size);
            position += samples[i].Size;
        }

        return payload;
    }

    private static (byte[] Ftyp, byte[] Moov) ReadInit(string path)
    {
        var bytes = File.ReadAllBytes(path);
        byte[]? ftyp = null;
        byte[]? moov = null;
        var position = 0;
        while ((ftyp is null || moov is null) && position + 8 <= bytes.Length)
        {
            var size = (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(position));
            var type = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(position + 4));
            if (type == FourCC.Ftyp)
            {
                ftyp = bytes.AsSpan(position, size).ToArray();
            }
            else if (type == FourCC.Moov)
            {
                moov = bytes.AsSpan(position, size).ToArray();
            }

            position += size;
        }

        return (ftyp ?? throw new InvalidDataException("no ftyp"), moov ?? throw new InvalidDataException("no moov"));
    }

    /// <summary>Finds a descendant of the moov box (the box at offset 0 of <paramref name="moov"/>).</summary>
    private static BoxSpan? FindPath(byte[] moov, params uint[] path)
    {
        var current = BoxSpan.Children(moov, 0, moov.Length)[0];
        foreach (var type in path)
        {
            if (BoxSpan.Find(BoxSpan.Children(moov, current), type) is not { } next)
            {
                return null;
            }

            current = next;
        }

        return current;
    }
}
