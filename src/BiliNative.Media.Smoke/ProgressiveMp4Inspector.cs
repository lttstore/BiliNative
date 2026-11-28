using System.Buffers.Binary;
using BiliNative.Media.Internal;

namespace BiliNative.Media.Smoke;

/// <summary>A track of a progressive MP4 as described by its sample table.</summary>
internal sealed class InspectedTrack
{
    public uint TrackId { get; init; }

    public string Handler { get; init; } = string.Empty;

    public string SampleEntry { get; init; } = string.Empty;

    public uint Timescale { get; init; }

    public ulong MdhdDuration { get; init; }

    public ulong TkhdDuration { get; init; }

    public uint TkhdFlags { get; init; }

    public List<EditEntry> Edits { get; init; } = [];

    public long[] Offsets { get; init; } = [];

    public int[] Sizes { get; init; } = [];

    public uint[] Durations { get; init; } = [];

    public int[] CompositionOffsets { get; init; } = [];

    public int SyncSampleCount { get; init; }

    public bool HasStss { get; init; }

    public bool HasCtts { get; init; }

    public int CttsVersion { get; init; }

    public int ChunkCount { get; init; }

    public string ChunkOffsetBox { get; init; } = string.Empty;

    public ulong MediaDuration => Durations.Aggregate(0UL, (sum, d) => sum + d);

    public long TotalBytes => Sizes.Aggregate(0L, (sum, s) => sum + s);
}

/// <summary>Independent reader for the progressive MP4 files the remuxer writes; used to check their structure.</summary>
internal sealed class ProgressiveMp4Inspector
{
    public List<string> TopLevel { get; } = [];

    public string MajorBrand { get; private set; } = string.Empty;

    public List<string> CompatibleBrands { get; } = [];

    public long MoovStart { get; private set; } = -1;

    public long MdatStart { get; private set; } = -1;

    public long MdatPayloadStart { get; private set; }

    public long MdatEnd { get; private set; }

    public uint MovieTimescale { get; private set; }

    public ulong MovieDuration { get; private set; }

    public uint NextTrackId { get; private set; }

    public List<InspectedTrack> Tracks { get; } = [];

    public Dictionary<string, string> TextTags { get; } = [];

    public (uint Type, int Length)? Cover { get; private set; }

    public static ProgressiveMp4Inspector Read(string path)
    {
        var result = new ProgressiveMp4Inspector();
        using var stream = File.OpenRead(path);
        var header = new byte[16];
        long position = 0;
        byte[]? moov = null;
        while (position < stream.Length)
        {
            stream.Position = position;
            stream.ReadExactly(header, 0, 8);
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            var type = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4));
            var headerLength = 8;
            if (size == 1)
            {
                stream.ReadExactly(header, 8, 8);
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(8));
                headerLength = 16;
            }
            else if (size == 0)
            {
                size = stream.Length - position;
            }

            result.TopLevel.Add(FourCC.ToString(type));
            if (type == FourCC.Ftyp)
            {
                var ftyp = new byte[size];
                stream.Position = position;
                stream.ReadExactly(ftyp);
                result.MajorBrand = FourCC.ToString(BinaryPrimitives.ReadUInt32BigEndian(ftyp.AsSpan(8)));
                for (var i = 16; i + 4 <= ftyp.Length; i += 4)
                {
                    result.CompatibleBrands.Add(FourCC.ToString(BinaryPrimitives.ReadUInt32BigEndian(ftyp.AsSpan(i))));
                }
            }
            else if (type == FourCC.Moov)
            {
                result.MoovStart = position;
                moov = new byte[size];
                stream.Position = position;
                stream.ReadExactly(moov);
            }
            else if (type == FourCC.Mdat)
            {
                result.MdatStart = position;
                result.MdatPayloadStart = position + headerLength;
                result.MdatEnd = position + size;
            }

            position += size;
        }

        if (moov is null)
        {
            throw new InvalidDataException("no moov");
        }

        result.ParseMoov(moov);
        return result;
    }

    private void ParseMoov(byte[] moov)
    {
        var root = BoxSpan.Children(moov, 0, moov.Length)[0];
        foreach (var box in BoxSpan.Children(moov, root))
        {
            if (box.Type == FourCC.Mvhd)
            {
                var r = new BoxContentReader(moov, box);
                var (version, _) = r.ReadFullBoxHeader();
                r.Skip(version == 1 ? 16 : 8);
                MovieTimescale = r.ReadUInt32();
                MovieDuration = version == 1 ? r.ReadUInt64() : r.ReadUInt32();
                r.Skip(76);
                NextTrackId = r.ReadUInt32();
            }
            else if (box.Type == FourCC.Trak)
            {
                Tracks.Add(ParseTrak(moov, box));
            }
            else if (box.Type == FourCC.Udta)
            {
                ParseUdta(moov, box);
            }
        }
    }

    private void ParseUdta(byte[] moov, BoxSpan udta)
    {
        var meta = BoxSpan.Find(BoxSpan.Children(moov, udta), FourCC.Meta);
        if (meta is not { } m)
        {
            return;
        }

        var ilst = BoxSpan.Find(BoxSpan.Children(moov, m, 4), FourCC.Ilst);
        if (ilst is not { } list)
        {
            return;
        }

        foreach (var item in BoxSpan.Children(moov, list))
        {
            var data = BoxSpan.Find(BoxSpan.Children(moov, item), FourCC.Data);
            if (data is not { } d)
            {
                continue;
            }

            var dataType = BinaryPrimitives.ReadUInt32BigEndian(moov.AsSpan(d.ContentStart));
            var value = moov.AsSpan(d.ContentStart + 8, d.ContentLength - 8);
            if (item.Type == FourCC.Covr)
            {
                Cover = (dataType, value.Length);
            }
            else
            {
                var key = new byte[4];
                BinaryPrimitives.WriteUInt32BigEndian(key, item.Type);
                TextTags[System.Text.Encoding.Latin1.GetString(key)] = System.Text.Encoding.UTF8.GetString(value);
            }
        }
    }

    private static InspectedTrack ParseTrak(byte[] moov, BoxSpan trak)
    {
        var children = BoxSpan.Children(moov, trak);
        var tkhd = new BoxContentReader(moov, BoxSpan.Find(children, FourCC.Tkhd)!.Value);
        var (tkhdVersion, tkhdFlags) = tkhd.ReadFullBoxHeader();
        tkhd.Skip(tkhdVersion == 1 ? 16 : 8);
        var trackId = tkhd.ReadUInt32();
        tkhd.Skip(4);
        var tkhdDuration = tkhdVersion == 1 ? tkhd.ReadUInt64() : tkhd.ReadUInt32();

        var edits = new List<EditEntry>();
        if (BoxSpan.Find(children, FourCC.Edts) is { } edts && BoxSpan.Find(BoxSpan.Children(moov, edts), FourCC.Elst) is { } elst)
        {
            var r = new BoxContentReader(moov, elst);
            var (v, _) = r.ReadFullBoxHeader();
            var count = r.ReadUInt32();
            for (var i = 0; i < count; i++)
            {
                var duration = v == 1 ? r.ReadUInt64() : r.ReadUInt32();
                var mediaTime = v == 1 ? r.ReadInt64() : r.ReadInt32();
                edits.Add(new EditEntry(duration, mediaTime, (short)r.ReadUInt16(), (short)r.ReadUInt16()));
            }
        }

        var mdia = BoxSpan.Find(children, FourCC.Mdia)!.Value;
        var mdiaChildren = BoxSpan.Children(moov, mdia);
        var mdhd = new BoxContentReader(moov, BoxSpan.Find(mdiaChildren, FourCC.Mdhd)!.Value);
        var (mdhdVersion, _) = mdhd.ReadFullBoxHeader();
        mdhd.Skip(mdhdVersion == 1 ? 16 : 8);
        var timescale = mdhd.ReadUInt32();
        var mdhdDuration = mdhdVersion == 1 ? mdhd.ReadUInt64() : mdhd.ReadUInt32();
        var hdlr = BoxSpan.Find(mdiaChildren, FourCC.Hdlr)!.Value;
        var handler = FourCC.ToString(BinaryPrimitives.ReadUInt32BigEndian(moov.AsSpan(hdlr.ContentStart + 8)));

        var minf = BoxSpan.Find(mdiaChildren, FourCC.Minf)!.Value;
        var stbl = BoxSpan.Find(BoxSpan.Children(moov, minf), FourCC.Stbl)!.Value;
        var tables = BoxSpan.Children(moov, stbl);

        var stsd = BoxSpan.Find(tables, FourCC.Stsd)!.Value;
        var entry = FourCC.ToString(BinaryPrimitives.ReadUInt32BigEndian(moov.AsSpan(stsd.ContentStart + 8 + 4)));

        var durations = new List<uint>();
        var stts = new BoxContentReader(moov, BoxSpan.Find(tables, FourCC.Stts)!.Value);
        stts.ReadFullBoxHeader();
        for (var n = stts.ReadUInt32(); n > 0; n--)
        {
            var count = stts.ReadUInt32();
            var delta = stts.ReadUInt32();
            for (var i = 0; i < count; i++)
            {
                durations.Add(delta);
            }
        }

        var sampleCount = durations.Count;
        var cto = new int[sampleCount];
        var hasCtts = false;
        var cttsVersion = 0;
        if (BoxSpan.Find(tables, FourCC.Ctts) is { } cttsBox)
        {
            hasCtts = true;
            var r = new BoxContentReader(moov, cttsBox);
            (var cv, _) = r.ReadFullBoxHeader();
            cttsVersion = cv;
            var index = 0;
            for (var n = r.ReadUInt32(); n > 0; n--)
            {
                var count = r.ReadUInt32();
                var offset = r.ReadInt32();
                for (var i = 0; i < count; i++)
                {
                    cto[index++] = offset;
                }
            }

            if (index != sampleCount)
            {
                throw new InvalidDataException($"ctts covers {index} samples, stts {sampleCount}");
            }
        }

        var syncCount = sampleCount;
        var hasStss = false;
        if (BoxSpan.Find(tables, FourCC.Stss) is { } stssBox)
        {
            hasStss = true;
            var r = new BoxContentReader(moov, stssBox);
            r.ReadFullBoxHeader();
            syncCount = (int)r.ReadUInt32();
        }

        var stsz = new BoxContentReader(moov, BoxSpan.Find(tables, FourCC.Stsz)!.Value);
        stsz.ReadFullBoxHeader();
        var constant = stsz.ReadUInt32();
        var stszCount = (int)stsz.ReadUInt32();
        if (stszCount != sampleCount)
        {
            throw new InvalidDataException($"stsz has {stszCount} samples, stts {sampleCount}");
        }

        var sizes = new int[sampleCount];
        for (var i = 0; i < sampleCount; i++)
        {
            sizes[i] = constant != 0 ? (int)constant : (int)stsz.ReadUInt32();
        }

        var chunkOffsets = new List<long>();
        var co64 = BoxSpan.Find(tables, FourCC.Co64);
        var stcoBox = co64 ?? BoxSpan.Find(tables, FourCC.Stco)!.Value;
        var stco = new BoxContentReader(moov, stcoBox);
        stco.ReadFullBoxHeader();
        for (var n = stco.ReadUInt32(); n > 0; n--)
        {
            chunkOffsets.Add(co64 is null ? stco.ReadUInt32() : (long)stco.ReadUInt64());
        }

        var stsc = new BoxContentReader(moov, BoxSpan.Find(tables, FourCC.Stsc)!.Value);
        stsc.ReadFullBoxHeader();
        var stscEntries = new List<(uint First, uint PerChunk)>();
        for (var n = stsc.ReadUInt32(); n > 0; n--)
        {
            var first = stsc.ReadUInt32();
            var perChunk = stsc.ReadUInt32();
            stsc.ReadUInt32();
            stscEntries.Add((first, perChunk));
        }

        var offsets = new long[sampleCount];
        var sample = 0;
        for (var c = 0; c < chunkOffsets.Count; c++)
        {
            var perChunk = stscEntries.Last(e => e.First <= c + 1).PerChunk;
            var offset = chunkOffsets[c];
            for (var i = 0; i < perChunk; i++)
            {
                offsets[sample] = offset;
                offset += sizes[sample];
                sample++;
            }
        }

        if (sample != sampleCount)
        {
            throw new InvalidDataException($"stsc/stco place {sample} samples, stts {sampleCount}");
        }

        return new InspectedTrack
        {
            TrackId = trackId,
            Handler = handler,
            SampleEntry = entry,
            Timescale = timescale,
            MdhdDuration = mdhdDuration,
            TkhdDuration = tkhdDuration,
            TkhdFlags = tkhdFlags,
            Edits = edits,
            Offsets = offsets,
            Sizes = sizes,
            Durations = [.. durations],
            CompositionOffsets = cto,
            SyncSampleCount = syncCount,
            HasStss = hasStss,
            HasCtts = hasCtts,
            CttsVersion = cttsVersion,
            ChunkCount = chunkOffsets.Count,
            ChunkOffsetBox = co64 is null ? "stco" : "co64",
        };
    }
}
