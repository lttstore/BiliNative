using System.Buffers.Binary;

namespace BiliNative.Media.Internal;

/// <summary>
/// Writes source tracks as a progressive MP4: <c>ftyp</c>, <c>moov</c> (rebuilt sample tables), then one <c>mdat</c>
/// whose chunks of about half a second are interleaved across tracks in presentation order.
/// </summary>
internal static class ProgressiveMp4Writer
{
    private const int CopyBufferSize = 8 * 1024 * 1024;
    private const int MaxSamplesPerChunk = 4096;
    private const uint DefaultMovieTimescale = 1000;

    /// <summary>tkhd flags: track enabled, in movie, in preview.</summary>
    private const uint TrackHeaderFlags = 0x7;

    private static readonly uint BrandIsom = FourCC.Parse("isom");
    private static readonly uint BrandIso2 = FourCC.Parse("iso2");
    private static readonly uint BrandMp41 = FourCC.Parse("mp41");
    private static readonly uint BrandMp42 = FourCC.Parse("mp42");
    private static readonly uint BrandM4a = FourCC.Parse("M4A ");

    private struct Chunk
    {
        public int Track;
        public int FirstSample;
        public int SampleCount;
        public int IndexInTrack;
        public ulong StartTime;
        public long Size;
        public long RelativeOffset;
        public uint DescriptionIndex;
    }

    private sealed class OutputTrack
    {
        public required SourceTrack Source { get; init; }

        public required List<int> ChunkIds { get; init; }

        public required List<EditEntry>? Edits { get; init; }

        /// <summary>Track duration in the output movie timescale (edit list total, else the media duration).</summary>
        public required ulong PresentationDuration { get; init; }

        public bool UseCo64 { get; set; }
    }

    private sealed class Layout
    {
        public required uint MovieTimescale { get; init; }

        public required List<OutputTrack> Tracks { get; init; }

        /// <summary>All chunks in write order.</summary>
        public required Chunk[] Chunks { get; init; }

        public required long PayloadSize { get; init; }
    }

    public static async Task WriteAsync(
        IReadOnlyList<SourceTrack> sources,
        string path,
        Mp4Brand brand,
        MediaTags? tags,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var layout = Plan(sources);
        var ftyp = BuildFtyp(brand);
        var largeMdat = layout.PayloadSize + 8 > uint.MaxValue;
        var mdatHeaderLength = largeMdat ? 16 : 8;

        // moov size depends only on stco/co64 choices; settle those, then build with the real data offset.
        int moovLength;
        while (true)
        {
            moovLength = BuildMoov(layout, 0, tags).Length;
            var dataStart = (long)ftyp.Length + moovLength + mdatHeaderLength;
            var changed = false;
            foreach (var track in layout.Tracks)
            {
                var needsCo64 = track.ChunkIds.Count > 0 &&
                    dataStart + layout.Chunks[track.ChunkIds[^1]].RelativeOffset > uint.MaxValue;
                if (needsCo64 && !track.UseCo64)
                {
                    track.UseCo64 = true;
                    changed = true;
                }
            }

            if (!changed)
            {
                break;
            }
        }

        var payloadStart = (long)ftyp.Length + moovLength + mdatHeaderLength;
        var moov = BuildMoov(layout, payloadStart, tags);
        if (moov.Length != moovLength)
        {
            throw new InvalidOperationException("The moov box size changed between layout passes.");
        }

        var mdatHeader = new byte[mdatHeaderLength];
        if (largeMdat)
        {
            BinaryPrimitives.WriteUInt32BigEndian(mdatHeader, 1);
            BinaryPrimitives.WriteUInt32BigEndian(mdatHeader.AsSpan(4), FourCC.Mdat);
            BinaryPrimitives.WriteUInt64BigEndian(mdatHeader.AsSpan(8), (ulong)(layout.PayloadSize + 16));
        }
        else
        {
            BinaryPrimitives.WriteUInt32BigEndian(mdatHeader, (uint)(layout.PayloadSize + 8));
            BinaryPrimitives.WriteUInt32BigEndian(mdatHeader.AsSpan(4), FourCC.Mdat);
        }

        var totalLength = payloadStart + layout.PayloadSize;
        var options = new FileStreamOptions
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
            Share = FileShare.None,
            BufferSize = 0,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
            PreallocationSize = totalLength,
        };

        await using var output = new FileStream(path, options);
        await output.WriteAsync(ftyp, cancellationToken).ConfigureAwait(false);
        await output.WriteAsync(moov, cancellationToken).ConfigureAwait(false);
        await output.WriteAsync(mdatHeader, cancellationToken).ConfigureAwait(false);
        await CopySamplesAsync(layout, output, progress, cancellationToken).ConfigureAwait(false);
        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        if (output.Length != totalLength)
        {
            throw new IOException($"Wrote {output.Length} bytes but the layout requires {totalLength}.");
        }
    }

    private static Layout Plan(IReadOnlyList<SourceTrack> sources)
    {
        var movieTimescale = sources[0].MovieTimescale != 0 ? sources[0].MovieTimescale : DefaultMovieTimescale;
        var chunks = new List<Chunk>();
        var tracks = new List<OutputTrack>(sources.Count);
        var timelineStarts = new double[sources.Count];
        for (var t = 0; t < sources.Count; t++)
        {
            var source = sources[t];
            var target = Math.Max(1UL, source.Timescale / 2UL);
            var chunkIds = new List<int>();
            ulong time = 0;
            var samples = source.Samples;
            var index = 0;
            while (index < samples.Count)
            {
                var chunk = new Chunk
                {
                    Track = t,
                    FirstSample = index,
                    IndexInTrack = chunkIds.Count,
                    StartTime = time,
                    DescriptionIndex = samples[index].DescriptionIndex,
                };
                ulong chunkDuration = 0;
                while (index < samples.Count &&
                       chunk.SampleCount < MaxSamplesPerChunk &&
                       chunkDuration < target &&
                       samples[index].DescriptionIndex == chunk.DescriptionIndex)
                {
                    chunk.SampleCount++;
                    chunk.Size += samples[index].Size;
                    chunkDuration += samples[index].Duration;
                    index++;
                }

                time += chunkDuration;
                chunkIds.Add(chunks.Count);
                chunks.Add(chunk);
            }

            var edits = BuildEdits(source, movieTimescale);
            timelineStarts[t] = LeadingEmptyEdit(edits) / (double)movieTimescale;
            var presentation = edits is null ? Rescale(source.MediaDuration, source.Timescale, movieTimescale) : SumDurations(edits);
            tracks.Add(new OutputTrack { Source = source, ChunkIds = chunkIds, Edits = edits, PresentationDuration = presentation });
        }

        // Chunks are written in movie-timeline order: decode time plus the track's leading empty edit.
        var keys = new double[chunks.Count];
        for (var i = 0; i < chunks.Count; i++)
        {
            keys[i] = timelineStarts[chunks[i].Track] + chunks[i].StartTime / (double)sources[chunks[i].Track].Timescale;
        }

        var order = Enumerable.Range(0, chunks.Count).ToArray();
        Array.Sort(order, (a, b) =>
        {
            var byTime = keys[a].CompareTo(keys[b]);
            if (byTime != 0)
            {
                return byTime;
            }

            return chunks[a].Track != chunks[b].Track ? chunks[a].Track.CompareTo(chunks[b].Track) : chunks[a].IndexInTrack.CompareTo(chunks[b].IndexInTrack);
        });

        var ordered = new Chunk[chunks.Count];
        var remap = new int[chunks.Count];
        long offset = 0;
        for (var i = 0; i < order.Length; i++)
        {
            var chunk = chunks[order[i]];
            chunk.RelativeOffset = offset;
            offset += chunk.Size;
            ordered[i] = chunk;
            remap[order[i]] = i;
        }

        foreach (var track in tracks)
        {
            for (var i = 0; i < track.ChunkIds.Count; i++)
            {
                track.ChunkIds[i] = remap[track.ChunkIds[i]];
            }
        }

        return new Layout { MovieTimescale = movieTimescale, Tracks = tracks, Chunks = ordered, PayloadSize = offset };
    }

    private static ulong LeadingEmptyEdit(List<EditEntry>? edits)
    {
        ulong total = 0;
        foreach (var edit in edits ?? [])
        {
            if (edit.MediaTime >= 0)
            {
                break;
            }

            total += edit.SegmentDuration;
        }

        return total;
    }

    /// <summary>
    /// Edit list for the output track, in the output movie timescale. Output samples start at decode time 0, so media
    /// times are shifted by the first <c>tfdt</c>; a track that starts later than 0 keeps its start through an empty edit.
    /// </summary>
    private static List<EditEntry>? BuildEdits(SourceTrack source, uint movieTimescale)
    {
        var shift = source.FirstDecodeTime;
        if (source.Edits is not { Count: > 0 } inputEdits)
        {
            if (shift == 0)
            {
                return null;
            }

            return
            [
                new EditEntry(Rescale(shift, source.Timescale, movieTimescale), -1, 1, 0),
                new EditEntry(Rescale(source.MediaDuration, source.Timescale, movieTimescale), 0, 1, 0),
            ];
        }

        var edits = new List<EditEntry>(inputEdits.Count + 1);
        foreach (var edit in inputEdits)
        {
            var duration = Rescale(edit.SegmentDuration, source.MovieTimescale, movieTimescale);
            if (edit.MediaTime < 0)
            {
                edits.Add(edit with { SegmentDuration = duration, MediaTime = -1 });
                continue;
            }

            var mediaTime = edit.MediaTime - (long)shift;
            if (mediaTime < 0)
            {
                var empty = Rescale((ulong)-mediaTime, source.Timescale, movieTimescale);
                if (empty > 0)
                {
                    edits.Add(new EditEntry(empty, -1, 1, 0));
                }

                if (duration > empty)
                {
                    duration -= empty;
                }
                else if (duration != 0)
                {
                    continue;
                }

                mediaTime = 0;
            }

            if (duration == 0)
            {
                // A zero segment duration in a fragmented file covers the rest of the media.
                var remaining = source.MediaDuration > (ulong)mediaTime ? source.MediaDuration - (ulong)mediaTime : 0;
                duration = Rescale(remaining, source.Timescale, movieTimescale);
            }

            edits.Add(edit with { SegmentDuration = duration, MediaTime = mediaTime });
        }

        return edits;
    }

    private static ulong SumDurations(List<EditEntry> edits)
    {
        ulong total = 0;
        foreach (var edit in edits)
        {
            total += edit.SegmentDuration;
        }

        return total;
    }

    internal static ulong Rescale(ulong value, uint from, uint to)
    {
        if (from == to || from == 0)
        {
            return value;
        }

        return (ulong)(((UInt128)value * to + from / 2) / from);
    }

    private static byte[] BuildFtyp(Mp4Brand brand)
    {
        var writer = new BoxWriter(64);
        writer.StartBox(FourCC.Ftyp);
        if (brand == Mp4Brand.Audio)
        {
            writer.WriteUInt32(BrandM4a);
            writer.WriteUInt32(0);
            writer.WriteUInt32(BrandM4a);
            writer.WriteUInt32(BrandMp42);
            writer.WriteUInt32(BrandIsom);
        }
        else
        {
            writer.WriteUInt32(BrandIsom);
            writer.WriteUInt32(0x200);
            writer.WriteUInt32(BrandIsom);
            writer.WriteUInt32(BrandIso2);
            writer.WriteUInt32(BrandMp41);
        }

        writer.EndBox();
        return writer.ToArray();
    }

    private static byte[] BuildMoov(Layout layout, long payloadStart, MediaTags? tags)
    {
        var sampleCount = layout.Tracks.Sum(t => t.Source.Samples.Count);
        var writer = new BoxWriter(1024 + sampleCount * 8 + (tags?.Cover?.Length ?? 0));
        writer.StartBox(FourCC.Moov);

        ulong movieDuration = 0;
        foreach (var track in layout.Tracks)
        {
            movieDuration = Math.Max(movieDuration, track.PresentationDuration);
        }

        WriteMvhd(writer, layout.Tracks[0].Source.Mvhd, layout.MovieTimescale, movieDuration, (uint)layout.Tracks.Count + 1);
        for (var i = 0; i < layout.Tracks.Count; i++)
        {
            WriteTrak(writer, layout, layout.Tracks[i], (uint)i + 1, payloadStart);
        }

        if (tags is not null && Mp4Metadata.HasItems(tags))
        {
            Mp4Metadata.WriteUdta(writer, tags);
        }

        writer.EndBox();
        return writer.ToArray();
    }

    private static void WriteMvhd(BoxWriter writer, byte[] source, uint timescale, ulong duration, uint nextTrackId)
    {
        var (version, created, modified, restStart) = ReadTimes(source, out _);
        var rest = source.AsSpan(restStart);

        // rate, volume, reserved, matrix and pre_defined follow the duration; next_track_ID ends the box.
        const int fixedFieldsLength = 76;
        var tail = rest[..Math.Min(fixedFieldsLength, rest.Length)];
        if (tail.Length != fixedFieldsLength)
        {
            throw new MediaFormatException("The 'mvhd' box is shorter than its fields require.");
        }

        var v1 = version == 1 || duration > uint.MaxValue || created > uint.MaxValue || modified > uint.MaxValue;
        writer.StartFullBox(FourCC.Mvhd, v1 ? (byte)1 : (byte)0, 0);
        WriteTime(writer, v1, created);
        WriteTime(writer, v1, modified);
        writer.WriteUInt32(timescale);
        WriteTime(writer, v1, duration);
        writer.WriteBytes(tail);
        writer.WriteUInt32(nextTrackId);
        writer.EndBox();
    }

    /// <summary>
    /// Reads the version, creation and modification time and timescale of an mvhd/mdhd-style header, and returns the
    /// offset in <paramref name="box"/> of the first field after the duration.
    /// </summary>
    private static (byte Version, ulong Created, ulong Modified, int RestStart) ReadTimes(byte[] box, out uint timescale)
    {
        var content = box.AsSpan(8);
        var version = content[0];
        var p = 4;
        ulong created, modified;
        if (version == 1)
        {
            created = BinaryPrimitives.ReadUInt64BigEndian(content[p..]);
            modified = BinaryPrimitives.ReadUInt64BigEndian(content[(p + 8)..]);
            timescale = BinaryPrimitives.ReadUInt32BigEndian(content[(p + 16)..]);
            p += 28;
        }
        else
        {
            created = BinaryPrimitives.ReadUInt32BigEndian(content[p..]);
            modified = BinaryPrimitives.ReadUInt32BigEndian(content[(p + 4)..]);
            timescale = BinaryPrimitives.ReadUInt32BigEndian(content[(p + 8)..]);
            p += 16;
        }

        return (version, created, modified, 8 + p);
    }

    private static void WriteTime(BoxWriter writer, bool version1, ulong value)
    {
        if (version1)
        {
            writer.WriteUInt64(value);
        }
        else
        {
            writer.WriteUInt32((uint)value);
        }
    }

    private static void WriteTrak(BoxWriter writer, Layout layout, OutputTrack track, uint trackId, long payloadStart)
    {
        var source = track.Source;
        writer.StartBox(FourCC.Trak);
        WriteTkhd(writer, source.Tkhd, trackId, track.PresentationDuration);

        if (track.Edits is { Count: > 0 } edits)
        {
            var v1 = edits.Any(e => e.SegmentDuration > uint.MaxValue || e.MediaTime > int.MaxValue || e.MediaTime < int.MinValue);
            writer.StartBox(FourCC.Edts);
            writer.StartFullBox(FourCC.Elst, v1 ? (byte)1 : (byte)0, 0);
            writer.WriteUInt32((uint)edits.Count);
            foreach (var edit in edits)
            {
                if (v1)
                {
                    writer.WriteUInt64(edit.SegmentDuration);
                    writer.WriteInt64(edit.MediaTime);
                }
                else
                {
                    writer.WriteUInt32((uint)edit.SegmentDuration);
                    writer.WriteInt32((int)edit.MediaTime);
                }

                writer.WriteInt16(edit.RateInteger);
                writer.WriteInt16(edit.RateFraction);
            }

            writer.EndBox();
            writer.EndBox();
        }

        writer.StartBox(FourCC.Mdia);
        foreach (var (type, box) in source.MdiaChildren)
        {
            switch (type)
            {
                case FourCC.Mdhd:
                    WriteMdhd(writer, source.Mdhd, source.MediaDuration);
                    break;
                case FourCC.Minf:
                    writer.StartBox(FourCC.Minf);
                    foreach (var (minfType, minfBox) in source.MinfChildren)
                    {
                        if (minfType == FourCC.Stbl)
                        {
                            WriteStbl(writer, layout, track, payloadStart);
                        }
                        else
                        {
                            writer.WriteBytes(minfBox);
                        }
                    }

                    writer.EndBox();
                    break;
                default:
                    writer.WriteBytes(box);
                    break;
            }
        }

        writer.EndBox();
        writer.EndBox();
    }

    private static void WriteTkhd(BoxWriter writer, byte[] source, uint trackId, ulong duration)
    {
        var content = source.AsSpan(8);
        if (content.Length < 4)
        {
            throw new MediaFormatException("The 'tkhd' box is shorter than its fields require.");
        }

        var version = content[0];
        ulong created, modified;
        int restStart;
        if (version == 1)
        {
            created = BinaryPrimitives.ReadUInt64BigEndian(content[4..]);
            modified = BinaryPrimitives.ReadUInt64BigEndian(content[12..]);
            restStart = 4 + 8 + 8 + 4 + 4 + 8;
        }
        else
        {
            created = BinaryPrimitives.ReadUInt32BigEndian(content[4..]);
            modified = BinaryPrimitives.ReadUInt32BigEndian(content[8..]);
            restStart = 4 + 4 + 4 + 4 + 4 + 4;
        }

        // reserved, layer, alternate_group, volume, reserved, matrix, width and height.
        const int fixedFieldsLength = 60;
        if (content.Length < restStart + fixedFieldsLength)
        {
            throw new MediaFormatException("The 'tkhd' box is shorter than its fields require.");
        }

        var v1 = version == 1 || duration > uint.MaxValue || created > uint.MaxValue || modified > uint.MaxValue;
        writer.StartFullBox(FourCC.Tkhd, v1 ? (byte)1 : (byte)0, TrackHeaderFlags);
        WriteTime(writer, v1, created);
        WriteTime(writer, v1, modified);
        writer.WriteUInt32(trackId);
        writer.WriteUInt32(0);
        WriteTime(writer, v1, duration);
        writer.WriteBytes(content.Slice(restStart, fixedFieldsLength));
        writer.EndBox();
    }

    private static void WriteMdhd(BoxWriter writer, byte[] source, ulong duration)
    {
        var (version, created, modified, restStart) = ReadTimes(source, out var timescale);
        var rest = source.AsSpan(restStart);
        if (rest.Length < 4)
        {
            throw new MediaFormatException("The 'mdhd' box is shorter than its fields require.");
        }

        var v1 = version == 1 || duration > uint.MaxValue || created > uint.MaxValue || modified > uint.MaxValue;
        writer.StartFullBox(FourCC.Mdhd, v1 ? (byte)1 : (byte)0, 0);
        WriteTime(writer, v1, created);
        WriteTime(writer, v1, modified);
        writer.WriteUInt32(timescale);
        WriteTime(writer, v1, duration);

        // language and pre_defined.
        writer.WriteBytes(rest[..4]);
        writer.EndBox();
    }

    private static void WriteStbl(BoxWriter writer, Layout layout, OutputTrack track, long payloadStart)
    {
        var samples = track.Source.Samples;
        writer.StartBox(FourCC.Stbl);
        writer.WriteBytes(track.Source.Stsd);
        WriteStts(writer, samples);
        WriteCtts(writer, samples);
        WriteStss(writer, samples);
        WriteStsc(writer, layout, track);
        WriteStsz(writer, samples);
        WriteChunkOffsets(writer, layout, track, payloadStart);
        writer.EndBox();
    }

    private static void WriteStts(BoxWriter writer, List<SampleEntry> samples)
    {
        writer.StartFullBox(FourCC.Stts, 0, 0);
        var countPosition = writer.Length;
        writer.WriteUInt32(0);
        uint entries = 0;
        var i = 0;
        while (i < samples.Count)
        {
            var delta = samples[i].Duration;
            uint run = 0;
            while (i < samples.Count && samples[i].Duration == delta)
            {
                run++;
                i++;
            }

            writer.WriteUInt32(run);
            writer.WriteUInt32(delta);
            entries++;
        }

        writer.PatchUInt32(countPosition, entries);
        writer.EndBox();
    }

    private static void WriteCtts(BoxWriter writer, List<SampleEntry> samples)
    {
        var anyOffset = false;
        var anyNegative = false;
        foreach (var sample in samples)
        {
            anyOffset |= sample.CompositionOffset != 0;
            anyNegative |= sample.CompositionOffset < 0;
        }

        if (!anyOffset)
        {
            return;
        }

        writer.StartFullBox(FourCC.Ctts, anyNegative ? (byte)1 : (byte)0, 0);
        var countPosition = writer.Length;
        writer.WriteUInt32(0);
        uint entries = 0;
        var i = 0;
        while (i < samples.Count)
        {
            var offset = samples[i].CompositionOffset;
            uint run = 0;
            while (i < samples.Count && samples[i].CompositionOffset == offset)
            {
                run++;
                i++;
            }

            writer.WriteUInt32(run);
            writer.WriteInt32(offset);
            entries++;
        }

        writer.PatchUInt32(countPosition, entries);
        writer.EndBox();
    }

    private static void WriteStss(BoxWriter writer, List<SampleEntry> samples)
    {
        if (samples.TrueForAll(s => s.IsSync))
        {
            return;
        }

        writer.StartFullBox(FourCC.Stss, 0, 0);
        var countPosition = writer.Length;
        writer.WriteUInt32(0);
        uint entries = 0;
        for (var i = 0; i < samples.Count; i++)
        {
            if (samples[i].IsSync)
            {
                writer.WriteUInt32((uint)i + 1);
                entries++;
            }
        }

        writer.PatchUInt32(countPosition, entries);
        writer.EndBox();
    }

    private static void WriteStsc(BoxWriter writer, Layout layout, OutputTrack track)
    {
        writer.StartFullBox(FourCC.Stsc, 0, 0);
        var countPosition = writer.Length;
        writer.WriteUInt32(0);
        uint entries = 0;
        var previousCount = -1;
        uint previousDescription = 0;
        for (var i = 0; i < track.ChunkIds.Count; i++)
        {
            var chunk = layout.Chunks[track.ChunkIds[i]];
            if (chunk.SampleCount == previousCount && chunk.DescriptionIndex == previousDescription)
            {
                continue;
            }

            writer.WriteUInt32((uint)i + 1);
            writer.WriteUInt32((uint)chunk.SampleCount);
            writer.WriteUInt32(chunk.DescriptionIndex);
            previousCount = chunk.SampleCount;
            previousDescription = chunk.DescriptionIndex;
            entries++;
        }

        writer.PatchUInt32(countPosition, entries);
        writer.EndBox();
    }

    private static void WriteStsz(BoxWriter writer, List<SampleEntry> samples)
    {
        writer.StartFullBox(FourCC.Stsz, 0, 0);
        var first = samples[0].Size;
        if (samples.TrueForAll(s => s.Size == first))
        {
            writer.WriteUInt32((uint)first);
            writer.WriteUInt32((uint)samples.Count);
        }
        else
        {
            writer.WriteUInt32(0);
            writer.WriteUInt32((uint)samples.Count);
            foreach (var sample in samples)
            {
                writer.WriteUInt32((uint)sample.Size);
            }
        }

        writer.EndBox();
    }

    private static void WriteChunkOffsets(BoxWriter writer, Layout layout, OutputTrack track, long payloadStart)
    {
        writer.StartFullBox(track.UseCo64 ? FourCC.Co64 : FourCC.Stco, 0, 0);
        writer.WriteUInt32((uint)track.ChunkIds.Count);
        foreach (var id in track.ChunkIds)
        {
            var offset = payloadStart + layout.Chunks[id].RelativeOffset;
            if (track.UseCo64)
            {
                writer.WriteUInt64((ulong)offset);
            }
            else
            {
                writer.WriteUInt32((uint)offset);
            }
        }

        writer.EndBox();
    }

    private static async Task CopySamplesAsync(Layout layout, FileStream output, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var handles = new Microsoft.Win32.SafeHandles.SafeFileHandle[layout.Tracks.Count];
        try
        {
            for (var i = 0; i < handles.Length; i++)
            {
                handles[i] = File.OpenHandle(
                    layout.Tracks[i].Source.Path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.Asynchronous | FileOptions.SequentialScan);
            }

            var copier = new SampleCopier(output, layout.PayloadSize, progress, cancellationToken);
            try
            {
                foreach (var (trackIndex, start, length) in CoalesceRuns(layout))
                {
                    await copier.CopyAsync(handles[trackIndex], layout.Tracks[trackIndex].Source.Path, start, length).ConfigureAwait(false);
                }

                await copier.CompleteAsync().ConfigureAwait(false);
            }
            catch
            {
                await copier.DrainAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            foreach (var handle in handles)
            {
                handle?.Dispose();
            }
        }
    }

    /// <summary>
    /// Gathers source ranges into large buffers and writes them out; one buffer is filled while the other is written.
    /// </summary>
    private sealed class SampleCopier(FileStream output, long total, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        private readonly byte[][] _buffers = [new byte[CopyBufferSize], new byte[CopyBufferSize]];
        private int _current;
        private int _fill;
        private long _written;
        private Task _pendingWrite = Task.CompletedTask;

        public async Task CopyAsync(Microsoft.Win32.SafeHandles.SafeFileHandle source, string sourcePath, long start, long length)
        {
            var position = start;
            var remaining = length;
            while (remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var count = (int)Math.Min(remaining, CopyBufferSize - _fill);
                var read = 0;
                while (read < count)
                {
                    var n = await RandomAccess.ReadAsync(
                        source, _buffers[_current].AsMemory(_fill + read, count - read), position + read, cancellationToken).ConfigureAwait(false);
                    if (n == 0)
                    {
                        throw new MediaFormatException($"'{sourcePath}' ended while copying sample data.");
                    }

                    read += n;
                }

                _fill += count;
                position += count;
                remaining -= count;
                if (_fill == CopyBufferSize)
                {
                    await FlushAsync().ConfigureAwait(false);
                }
            }
        }

        public async Task CompleteAsync()
        {
            if (_fill > 0)
            {
                await FlushAsync().ConfigureAwait(false);
            }

            await _pendingWrite.ConfigureAwait(false);
            progress?.Report(1);
        }

        /// <summary>Waits for an in-flight write so the output stream is not disposed under it; its error is superseded.</summary>
        public async Task DrainAsync()
        {
            try
            {
                await _pendingWrite.ConfigureAwait(false);
            }
            catch (Exception)
            {
            }
        }

        private async Task FlushAsync()
        {
            await _pendingWrite.ConfigureAwait(false);
            _written += _fill;
            _pendingWrite = output.WriteAsync(_buffers[_current].AsMemory(0, _fill), cancellationToken).AsTask();
            _current ^= 1;
            _fill = 0;
            progress?.Report(total == 0 ? 1 : (double)_written / total);
        }
    }

    /// <summary>Source byte ranges in write order, with ranges that continue each other merged.</summary>
    private static IEnumerable<(int Track, long Start, long Length)> CoalesceRuns(Layout layout)
    {
        var runTrack = -1;
        long runStart = 0;
        long runLength = 0;
        foreach (var chunk in layout.Chunks)
        {
            var samples = layout.Tracks[chunk.Track].Source.Samples;
            for (var i = chunk.FirstSample; i < chunk.FirstSample + chunk.SampleCount; i++)
            {
                var sample = samples[i];
                if (sample.Size == 0)
                {
                    continue;
                }

                if (chunk.Track == runTrack && sample.Offset == runStart + runLength)
                {
                    runLength += sample.Size;
                    continue;
                }

                if (runLength > 0)
                {
                    yield return (runTrack, runStart, runLength);
                }

                runTrack = chunk.Track;
                runStart = sample.Offset;
                runLength = sample.Size;
            }
        }

        if (runLength > 0)
        {
            yield return (runTrack, runStart, runLength);
        }
    }
}
