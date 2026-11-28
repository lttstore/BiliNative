namespace BiliNative.Media.Internal;

/// <summary>One sample of a track: where its bytes are in the source file and how it is timed.</summary>
internal struct SampleEntry
{
    public long Offset;
    public int Size;
    public uint Duration;
    public int CompositionOffset;
    public uint DescriptionIndex;
    public bool IsSync;
}

/// <summary>An edit list entry; <see cref="MediaTime"/> -1 marks an empty edit.</summary>
internal readonly record struct EditEntry(ulong SegmentDuration, long MediaTime, short RateInteger, short RateFraction);

/// <summary>The single track of a fragmented MP4 input, with its header boxes and every sample from its fragments.</summary>
internal sealed class SourceTrack
{
    public required string Path { get; init; }

    public required long FileLength { get; init; }

    /// <summary>The input's <c>mvhd</c> box (with header).</summary>
    public required byte[] Mvhd { get; init; }

    /// <summary>Timescale of the input's <c>mvhd</c>; edit list segment durations are in this unit.</summary>
    public required uint MovieTimescale { get; init; }

    /// <summary>The input's <c>tkhd</c> box (with header).</summary>
    public required byte[] Tkhd { get; init; }

    public required uint TrackId { get; init; }

    /// <summary>The input's <c>mdhd</c> box (with header).</summary>
    public required byte[] Mdhd { get; init; }

    /// <summary>Media timescale from <c>mdhd</c>; sample durations and decode times are in this unit.</summary>
    public required uint Timescale { get; init; }

    /// <summary>Handler type from <c>hdlr</c> (<c>vide</c>, <c>soun</c>, ...).</summary>
    public required uint HandlerType { get; init; }

    /// <summary><c>mdia</c> children in input order (with headers); <c>mdhd</c> and <c>minf</c> are rebuilt.</summary>
    public required List<(uint Type, byte[] Box)> MdiaChildren { get; init; }

    /// <summary><c>minf</c> children in input order (with headers); <c>stbl</c> is rebuilt.</summary>
    public required List<(uint Type, byte[] Box)> MinfChildren { get; init; }

    /// <summary>The input's <c>stsd</c> box (with header), copied verbatim.</summary>
    public required byte[] Stsd { get; init; }

    /// <summary>Edit list of the input, or null when it has none.</summary>
    public required IReadOnlyList<EditEntry>? Edits { get; init; }

    /// <summary>Decode time of the first sample (first <c>tfdt</c>), in <see cref="Timescale"/> units.</summary>
    public ulong FirstDecodeTime { get; set; }

    public List<SampleEntry> Samples { get; } = [];

    /// <summary>Sum of sample durations, in <see cref="Timescale"/> units.</summary>
    public ulong MediaDuration { get; set; }

    public long TotalSampleBytes { get; set; }
}
