namespace BiliNative.Network.Models;

/// <summary>Where the danmaku mask of a part is and how often it samples the video.</summary>
/// <param name="Url">Absolute URL of the <c>.webmask</c> file; it needs no authentication.</param>
/// <param name="Fps">Mask frames per second of video.</param>
public sealed record DanmakuMaskSource(long Cid, int Fps, string Url);

/// <summary>One gzip-compressed run of mask frames in a <c>.webmask</c> file.</summary>
/// <param name="StartMilliseconds">Video time of the first frame of the segment.</param>
/// <param name="Offset">Byte offset of the segment in the file.</param>
/// <param name="Length">Byte length of the segment.</param>
public readonly record struct DanmakuMaskSegment(long StartMilliseconds, long Offset, long Length);

/// <summary>The segment table of a <c>.webmask</c> file.</summary>
public sealed class DanmakuMaskIndex
{
    internal DanmakuMaskIndex(DanmakuMaskSource source, IReadOnlyList<DanmakuMaskSegment> segments, long fileLength)
    {
        Source = source;
        Segments = segments;
        FileLength = fileLength;
    }

    public DanmakuMaskSource Source { get; }

    /// <summary>Segments by start time.</summary>
    public IReadOnlyList<DanmakuMaskSegment> Segments { get; }

    public long FileLength { get; }

    /// <summary>Index of the segment that covers <paramref name="milliseconds"/> of video; -1 before the first.</summary>
    public int SegmentAt(long milliseconds)
    {
        int low = 0, high = Segments.Count - 1, found = -1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            if (Segments[middle].StartMilliseconds <= milliseconds)
            {
                found = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }
        return found;
    }
}

/// <summary>
/// One mask frame: an SVG whose filled paths mark where danmaku may show; danmaku are hidden outside them (over
/// the people in the picture). The SVG's view box spans the video picture, its long side 320 units.
/// </summary>
/// <param name="TimeMilliseconds">Video time the frame belongs to.</param>
public sealed record DanmakuMaskFrame(long TimeMilliseconds, string Svg);
