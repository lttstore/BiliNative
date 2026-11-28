using System.Buffers.Binary;

namespace BiliNative.Media.Internal;

/// <summary>
/// Reads a fragmented MP4 (ISO/IEC 14496-12) holding one track: the <c>moov</c> header boxes and the sample table
/// described by every <c>moof</c>. Only box headers, <c>moov</c> and <c>moof</c> are read; sample data is skipped.
/// </summary>
internal static class FragmentedMp4Reader
{
    private const int MaxHeaderBoxSize = 256 * 1024 * 1024;

    /// <summary>Upper bound on samples per track (about 230 hours of 60 fps video), guarding against corrupt run counts.</summary>
    private const int MaxSamples = 50_000_000;

    private const uint TfhdBaseDataOffset = 0x01;
    private const uint TfhdSampleDescriptionIndex = 0x02;
    private const uint TfhdDefaultSampleDuration = 0x08;
    private const uint TfhdDefaultSampleSize = 0x10;
    private const uint TfhdDefaultSampleFlags = 0x20;
    private const uint TfhdDurationIsEmpty = 0x10000;
    private const uint TfhdDefaultBaseIsMoof = 0x20000;

    private const uint TrunDataOffset = 0x01;
    private const uint TrunFirstSampleFlags = 0x04;
    private const uint TrunSampleDuration = 0x100;
    private const uint TrunSampleSize = 0x200;
    private const uint TrunSampleFlags = 0x400;
    private const uint TrunSampleCompositionOffset = 0x800;

    /// <summary><c>sample_is_non_sync_sample</c> bit of the sample flags.</summary>
    private const uint NonSyncSample = 0x10000;

    private readonly record struct TrackDefaults(uint DescriptionIndex, uint Duration, uint Size, uint Flags);

    public static SourceTrack Read(string path, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan);
        var fileLength = stream.Length;
        SourceTrack? track = null;
        TrackDefaults defaults = default;
        ulong expectedDecodeTime = 0;
        Span<byte> header = stackalloc byte[16];

        long position = 0;
        while (position < fileLength)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (fileLength - position < 8)
            {
                throw new MediaFormatException($"'{path}' ends with {fileLength - position} stray bytes after the last box.");
            }

            stream.Position = position;
            stream.ReadExactly(header[..8]);
            var size = (long)BinaryPrimitives.ReadUInt32BigEndian(header);
            var type = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
            var headerLength = 8;
            if (size == 1)
            {
                if (fileLength - position < 16)
                {
                    throw new MediaFormatException($"'{path}' is truncated inside the header of box '{FourCC.ToString(type)}'.");
                }

                stream.ReadExactly(header[8..16]);
                var large = BinaryPrimitives.ReadUInt64BigEndian(header[8..]);
                size = large > long.MaxValue ? -1 : (long)large;
                headerLength = 16;
            }
            else if (size == 0)
            {
                size = fileLength - position;
            }

            if (size < headerLength)
            {
                throw new MediaFormatException($"Box '{FourCC.ToString(type)}' at byte {position} of '{path}' has an invalid size.");
            }

            if (size > fileLength - position)
            {
                throw new MediaFormatException(
                    $"'{path}' is truncated: box '{FourCC.ToString(type)}' at byte {position} needs {size} bytes but only {fileLength - position} remain.");
            }

            switch (type)
            {
                case FourCC.Moov:
                    if (track is not null)
                    {
                        throw new MediaFormatException($"'{path}' contains more than one 'moov' box.");
                    }

                    var moov = ReadBox(stream, position, size, type, path);
                    (track, defaults) = ParseMoov(moov, path, fileLength);
                    break;

                case FourCC.Moof:
                    if (track is null)
                    {
                        throw new MediaFormatException($"'{path}' has a 'moof' box before its 'moov' box.");
                    }

                    var moof = ReadBox(stream, position, size, type, path);
                    ParseMoof(moof, position, track, defaults, ref expectedDecodeTime);
                    break;

                // ftyp, styp, sidx, ssix, emsg, prft, mdat, free, skip, udta, meta and unknown boxes carry nothing needed here.
            }

            position += size;
        }

        if (track is null)
        {
            throw new MediaFormatException($"'{path}' has no 'moov' box; it is not an MP4 file.");
        }

        if (track.Samples.Count == 0)
        {
            throw new MediaFormatException($"'{path}' has no samples in its movie fragments.");
        }

        return track;
    }

    private static byte[] ReadBox(FileStream stream, long position, long size, uint type, string path)
    {
        if (size > MaxHeaderBoxSize)
        {
            throw new MediaFormatException($"Box '{FourCC.ToString(type)}' in '{path}' is {size} bytes, larger than supported.");
        }

        var buffer = new byte[size];
        stream.Position = position;
        stream.ReadExactly(buffer);
        return buffer;
    }

    private static (SourceTrack Track, TrackDefaults Defaults) ParseMoov(byte[] moov, string path, long fileLength)
    {
        var root = BoxSpan.Children(moov, 0, moov.Length)[0];
        var children = BoxSpan.Children(moov, root);

        var mvhd = BoxSpan.Find(children, FourCC.Mvhd) ?? throw new MediaFormatException($"'{path}' has no 'mvhd' box.");
        var mvhdReader = new BoxContentReader(moov, mvhd);
        var (mvhdVersion, _) = mvhdReader.ReadFullBoxHeader();
        mvhdReader.Skip(mvhdVersion == 1 ? 16 : 8);
        var movieTimescale = mvhdReader.ReadUInt32();

        var traks = children.Where(b => b.Type == FourCC.Trak).ToList();
        if (traks.Count != 1)
        {
            throw new MediaFormatException(
                $"'{path}' contains {traks.Count} tracks; each input must hold exactly one track (a single DASH representation).");
        }

        var trak = traks[0];
        var trakChildren = BoxSpan.Children(moov, trak);
        var tkhd = BoxSpan.Find(trakChildren, FourCC.Tkhd) ?? throw new MediaFormatException($"'{path}' has no 'tkhd' box.");
        var tkhdReader = new BoxContentReader(moov, tkhd);
        var (tkhdVersion, _) = tkhdReader.ReadFullBoxHeader();
        tkhdReader.Skip(tkhdVersion == 1 ? 16 : 8);
        var trackId = tkhdReader.ReadUInt32();

        IReadOnlyList<EditEntry>? edits = null;
        if (BoxSpan.Find(trakChildren, FourCC.Edts) is { } edts &&
            BoxSpan.Find(BoxSpan.Children(moov, edts), FourCC.Elst) is { } elst)
        {
            edits = ParseElst(moov, elst);
        }

        var mdia = BoxSpan.Find(trakChildren, FourCC.Mdia) ?? throw new MediaFormatException($"'{path}' has no 'mdia' box.");
        var mdiaChildren = BoxSpan.Children(moov, mdia);
        var mdhd = BoxSpan.Find(mdiaChildren, FourCC.Mdhd) ?? throw new MediaFormatException($"'{path}' has no 'mdhd' box.");
        var mdhdReader = new BoxContentReader(moov, mdhd);
        var (mdhdVersion, _) = mdhdReader.ReadFullBoxHeader();
        mdhdReader.Skip(mdhdVersion == 1 ? 16 : 8);
        var timescale = mdhdReader.ReadUInt32();
        if (timescale == 0)
        {
            throw new MediaFormatException($"'{path}' has a media timescale of 0.");
        }

        var hdlr = BoxSpan.Find(mdiaChildren, FourCC.Hdlr) ?? throw new MediaFormatException($"'{path}' has no 'hdlr' box.");
        var hdlrReader = new BoxContentReader(moov, hdlr);
        hdlrReader.Skip(8);
        var handlerType = hdlrReader.ReadUInt32();

        var minf = BoxSpan.Find(mdiaChildren, FourCC.Minf) ?? throw new MediaFormatException($"'{path}' has no 'minf' box.");
        var minfChildren = BoxSpan.Children(moov, minf);
        var stbl = BoxSpan.Find(minfChildren, FourCC.Stbl) ?? throw new MediaFormatException($"'{path}' has no 'stbl' box.");
        var stblChildren = BoxSpan.Children(moov, stbl);
        var stsd = BoxSpan.Find(stblChildren, FourCC.Stsd) ?? throw new MediaFormatException($"'{path}' has no 'stsd' box.");
        if (HasSamplesInMoov(moov, stblChildren))
        {
            throw new MediaFormatException(
                $"'{path}' stores samples in its 'moov' sample table; only fragmented MP4 (samples in 'moof' fragments) is supported.");
        }

        var defaults = new TrackDefaults(1, 0, 0, 0);
        var trexFound = false;
        if (BoxSpan.Find(children, FourCC.Mvex) is { } mvex)
        {
            foreach (var trex in BoxSpan.Children(moov, mvex).Where(b => b.Type == FourCC.Trex))
            {
                var reader = new BoxContentReader(moov, trex);
                reader.ReadFullBoxHeader();
                if (reader.ReadUInt32() != trackId)
                {
                    continue;
                }

                defaults = new TrackDefaults(reader.ReadUInt32(), reader.ReadUInt32(), reader.ReadUInt32(), reader.ReadUInt32());
                trexFound = true;
            }
        }

        if (!trexFound)
        {
            throw new MediaFormatException($"'{path}' has no 'mvex/trex' box for its track; it is not a fragmented MP4.");
        }

        var track = new SourceTrack
        {
            Path = path,
            FileLength = fileLength,
            Mvhd = mvhd.Copy(moov),
            MovieTimescale = movieTimescale,
            Tkhd = tkhd.Copy(moov),
            TrackId = trackId,
            Mdhd = mdhd.Copy(moov),
            Timescale = timescale,
            HandlerType = handlerType,
            MdiaChildren = mdiaChildren.Select(b => (b.Type, b.Copy(moov))).ToList(),
            MinfChildren = minfChildren.Select(b => (b.Type, b.Copy(moov))).ToList(),
            Stsd = stsd.Copy(moov),
            Edits = edits,
        };
        return (track, defaults);
    }

    private static List<EditEntry> ParseElst(byte[] buffer, BoxSpan elst)
    {
        var reader = new BoxContentReader(buffer, elst);
        var (version, _) = reader.ReadFullBoxHeader();
        var count = reader.ReadUInt32();
        var entrySize = version == 1 ? 20 : 12;
        if (count > (uint)(reader.Remaining / entrySize))
        {
            throw new MediaFormatException("The 'elst' box is shorter than its entry count requires.");
        }

        var entries = new List<EditEntry>((int)count);
        for (var i = 0; i < count; i++)
        {
            var duration = version == 1 ? reader.ReadUInt64() : reader.ReadUInt32();
            var mediaTime = version == 1 ? reader.ReadInt64() : reader.ReadInt32();
            var rateInteger = (short)reader.ReadUInt16();
            var rateFraction = (short)reader.ReadUInt16();
            entries.Add(new EditEntry(duration, mediaTime, rateInteger, rateFraction));
        }

        return entries;
    }

    private static bool HasSamplesInMoov(byte[] buffer, List<BoxSpan> stblChildren)
    {
        foreach (var box in stblChildren)
        {
            if (box.Type is FourCC.Stsz or FourCC.Stz2)
            {
                var reader = new BoxContentReader(buffer, box);
                reader.ReadFullBoxHeader();
                reader.Skip(4);
                return reader.ReadUInt32() != 0;
            }
        }

        return false;
    }

    private static void ParseMoof(
        byte[] moof,
        long moofStart,
        SourceTrack track,
        TrackDefaults trex,
        ref ulong expectedDecodeTime)
    {
        var root = BoxSpan.Children(moof, 0, moof.Length)[0];
        var trafIndex = 0;
        long previousTrafDataEnd = moofStart;
        foreach (var traf in BoxSpan.Children(moof, root))
        {
            if (traf.Type != FourCC.Traf)
            {
                continue;
            }

            var trafChildren = BoxSpan.Children(moof, traf);
            var tfhdBox = BoxSpan.Find(trafChildren, FourCC.Tfhd) ??
                throw new MediaFormatException($"A 'traf' box at byte {moofStart + traf.Start} of '{track.Path}' has no 'tfhd'.");

            var tfhd = new BoxContentReader(moof, tfhdBox);
            var (_, tfhdFlags) = tfhd.ReadFullBoxHeader();
            var trackId = tfhd.ReadUInt32();
            if (trackId != track.TrackId)
            {
                throw new MediaFormatException(
                    $"'{track.Path}' has a fragment for track {trackId}, but its only track is {track.TrackId}.");
            }

            long baseOffset;
            if ((tfhdFlags & TfhdBaseDataOffset) != 0)
            {
                var explicitBase = tfhd.ReadUInt64();
                baseOffset = explicitBase > long.MaxValue ? -1 : (long)explicitBase;
            }
            else if ((tfhdFlags & TfhdDefaultBaseIsMoof) != 0 || trafIndex == 0)
            {
                baseOffset = moofStart;
            }
            else
            {
                baseOffset = previousTrafDataEnd;
            }

            var descriptionIndex = (tfhdFlags & TfhdSampleDescriptionIndex) != 0 ? tfhd.ReadUInt32() : trex.DescriptionIndex;
            if (descriptionIndex == 0)
            {
                descriptionIndex = 1;
            }

            var defaultDuration = (tfhdFlags & TfhdDefaultSampleDuration) != 0 ? tfhd.ReadUInt32() : trex.Duration;
            var defaultSize = (tfhdFlags & TfhdDefaultSampleSize) != 0 ? tfhd.ReadUInt32() : trex.Size;
            var defaultFlags = (tfhdFlags & TfhdDefaultSampleFlags) != 0 ? tfhd.ReadUInt32() : trex.Flags;

            if (BoxSpan.Find(trafChildren, FourCC.Tfdt) is { } tfdtBox)
            {
                var tfdt = new BoxContentReader(moof, tfdtBox);
                var (tfdtVersion, _) = tfdt.ReadFullBoxHeader();
                var decodeTime = tfdtVersion == 1 ? tfdt.ReadUInt64() : tfdt.ReadUInt32();
                AlignDecodeTime(track, decodeTime, ref expectedDecodeTime);
            }

            var cursor = baseOffset;
            var firstRun = true;
            foreach (var trunBox in trafChildren)
            {
                if (trunBox.Type != FourCC.Trun)
                {
                    continue;
                }

                var trun = new BoxContentReader(moof, trunBox);
                var (_, trunFlags) = trun.ReadFullBoxHeader();
                var sampleCount = trun.ReadUInt32();
                long dataStart = (trunFlags & TrunDataOffset) != 0 ? baseOffset + trun.ReadInt32() : firstRun ? baseOffset : cursor;
                var firstSampleFlags = (trunFlags & TrunFirstSampleFlags) != 0 ? trun.ReadUInt32() : (uint?)null;

                var perSample = 4 * (((trunFlags & TrunSampleDuration) != 0 ? 1 : 0) + ((trunFlags & TrunSampleSize) != 0 ? 1 : 0) +
                    ((trunFlags & TrunSampleFlags) != 0 ? 1 : 0) + ((trunFlags & TrunSampleCompositionOffset) != 0 ? 1 : 0));
                if (perSample > 0 && sampleCount > (uint)(trun.Remaining / perSample))
                {
                    throw new MediaFormatException($"A 'trun' box in '{track.Path}' is shorter than its sample count requires.");
                }

                if (sampleCount > (uint)(MaxSamples - track.Samples.Count))
                {
                    throw new MediaFormatException($"'{track.Path}' declares more samples than supported.");
                }

                if (baseOffset < 0 || dataStart < 0)
                {
                    throw new MediaFormatException($"A 'trun' box in '{track.Path}' points before the start of the file.");
                }

                var offset = dataStart;
                for (var i = 0; i < sampleCount; i++)
                {
                    var duration = (trunFlags & TrunSampleDuration) != 0 ? trun.ReadUInt32() : defaultDuration;
                    var size = (trunFlags & TrunSampleSize) != 0 ? trun.ReadUInt32() : defaultSize;
                    var flags = (trunFlags & TrunSampleFlags) != 0 ? trun.ReadUInt32() : i == 0 && firstSampleFlags is { } first ? first : defaultFlags;

                    // Version 0 offsets are unsigned by the specification, but writers emit the signed form; values above
                    // 2^31 only occur as negative offsets, so both versions read as signed.
                    var compositionOffset = (trunFlags & TrunSampleCompositionOffset) != 0 ? trun.ReadInt32() : 0;

                    if (size > int.MaxValue || offset + size > track.FileLength)
                    {
                        throw new MediaFormatException(
                            $"A sample of '{track.Path}' lies outside the file (byte {offset}, {size} bytes); the file may be truncated.");
                    }

                    if (track.Samples.Count == 0)
                    {
                        track.FirstDecodeTime = expectedDecodeTime;
                    }

                    track.Samples.Add(new SampleEntry
                    {
                        Offset = offset,
                        Size = (int)size,
                        Duration = duration,
                        CompositionOffset = compositionOffset,
                        DescriptionIndex = descriptionIndex,
                        IsSync = (flags & NonSyncSample) == 0,
                    });
                    offset += size;
                    track.MediaDuration += duration;
                    track.TotalSampleBytes += size;
                    expectedDecodeTime += duration;
                }

                cursor = offset;
                firstRun = false;
            }

            if ((tfhdFlags & TfhdDurationIsEmpty) != 0 && firstRun && defaultDuration > 0)
            {
                // An empty fragment spans default_sample_duration with no samples: a gap on the track timeline.
                AlignDecodeTime(track, expectedDecodeTime + defaultDuration, ref expectedDecodeTime);
            }

            previousTrafDataEnd = cursor;
            trafIndex++;
        }
    }

    /// <summary>
    /// Applies a <c>tfdt</c> value. Before the first sample it sets the track start; later, a gap or overlap against the
    /// summed durations is absorbed by the previous sample's duration so the progressive timeline matches the fragments.
    /// </summary>
    private static void AlignDecodeTime(SourceTrack track, ulong decodeTime, ref ulong expectedDecodeTime)
    {
        if (track.Samples.Count == 0)
        {
            expectedDecodeTime = decodeTime;
            return;
        }

        if (decodeTime == expectedDecodeTime)
        {
            return;
        }

        var lastIndex = track.Samples.Count - 1;
        var last = track.Samples[lastIndex];
        if (decodeTime > expectedDecodeTime)
        {
            var gap = decodeTime - expectedDecodeTime;
            if (last.Duration + gap > uint.MaxValue)
            {
                return;
            }

            last.Duration += (uint)gap;
            track.MediaDuration += gap;
        }
        else
        {
            var overlap = expectedDecodeTime - decodeTime;
            if (overlap >= last.Duration)
            {
                return;
            }

            last.Duration -= (uint)overlap;
            track.MediaDuration -= overlap;
        }

        track.Samples[lastIndex] = last;
        expectedDecodeTime = decodeTime;
    }
}
