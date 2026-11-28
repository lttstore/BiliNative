using BiliNative.Network;
using BiliNative.Network.Apis;
using BiliNative.Network.Media;
using BiliNative.Network.Models;

namespace BiliNative.App.Player;

/// <summary>The mask of one instant of the video: where danmaku may show.</summary>
/// <param name="TimeMilliseconds">Video time of the mask frame; it identifies the frame, so a change tells that the picture is new.</param>
internal readonly record struct DanmakuMaskPicture(long TimeMilliseconds, DanmakuMaskShape Shape);

/// <summary>
/// The mask frames of one part (<see cref="DanmakuMaskSource"/>), loaded around the playhead. The file is read in
/// batches of <see cref="BatchSegments"/> segments, one range request each: the batch under the playhead, the next
/// one once the playhead is half-way through, and the one before is kept while it is still near. Frames are parsed
/// on background threads. <see cref="FrameAt"/> may be called from any thread.
/// </summary>
internal sealed class DanmakuMaskTimeline : IDisposable
{
    /// <summary>Segments (about ten seconds of video each) read with one request: about 220 seconds.</summary>
    public const int BatchSegments = 22;

    private const int DefaultFps = 30;

    /// <summary>Time a failed batch waits before it is requested again.</summary>
    private const long RetryMilliseconds = 5000;

    private readonly Lock _sync = new();
    private readonly long[] _segmentStarts;
    private readonly int _fps;
    private readonly Func<int, int, CancellationToken, Task<IReadOnlyList<DanmakuMaskFrame>>> _loader;
    private readonly Action<string>? _log;
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<int, Batch> _batches = [];
    private DanmakuMaskPicture? _last;
    private bool _disposed;

    /// <param name="segmentStarts">Video time of the first frame of each segment, in milliseconds, ascending.</param>
    /// <param name="fps">Mask frames per second of video.</param>
    /// <param name="loader">Frames of <c>count</c> consecutive segments from the given one, ordered by time.</param>
    public DanmakuMaskTimeline(
        IReadOnlyList<long> segmentStarts,
        int fps,
        Func<int, int, CancellationToken, Task<IReadOnlyList<DanmakuMaskFrame>>> loader,
        Action<string>? log = null)
    {
        _segmentStarts = [.. segmentStarts];
        _fps = fps > 0 ? fps : DefaultFps;
        _loader = loader;
        _log = log;
    }

    /// <summary>Reads the segment table of <paramref name="source"/> and returns the timeline over it.</summary>
    public static async Task<DanmakuMaskTimeline> OpenAsync(
        DanmakuApi danmaku, DanmakuMaskSource source, Action<string>? log, CancellationToken cancellationToken)
    {
        var index = await danmaku.GetMaskIndexAsync(source, cancellationToken).ConfigureAwait(false);
        return new DanmakuMaskTimeline(
            [.. index.Segments.Select(static segment => segment.StartMilliseconds)],
            source.Fps,
            (first, count, token) => danmaku.GetMaskFramesAsync(index, first, count, token),
            log);
    }

    /// <summary>
    /// The mask for the video time <paramref name="seconds"/>, and the loading that follows from it. Null while
    /// the segment under the playhead has no data. When the loaded data has no frame for the instant, the one
    /// returned last stays.
    /// </summary>
    public DanmakuMaskPicture? FrameAt(double seconds)
    {
        lock (_sync)
        {
            if (_disposed || _segmentStarts.Length == 0)
            {
                return null;
            }
            var segment = SegmentAt(_segmentStarts, (long)Math.Floor(seconds * 1000));
            if (segment < 0)
            {
                return _last = null;
            }
            Plan(segment);

            var batch = segment / BatchSegments;
            if (!_batches.TryGetValue(batch, out var current) || current.Data is not { } data)
            {
                return _last = null;
            }

            var index = FindFrame(data.Times, seconds, _fps);
            if (index >= 0)
            {
                return _last = new DanmakuMaskPicture(data.Times[index], data.Shapes[index]);
            }
            // The wanted instant may fall in the first frames of the batch that follows.
            if (_batches.TryGetValue(batch + 1, out var next) && next.Data is { } following
                && FindFrame(following.Times, seconds, _fps) is >= 0 and var ahead)
            {
                return _last = new DanmakuMaskPicture(following.Times[ahead], following.Shapes[ahead]);
            }
            return _last;
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _cts.Cancel();
            _batches.Clear();
            _last = null;
        }
        _cts.Dispose();
    }

    /// <summary>
    /// Index of the first frame whose time lies in [t + 1/fps, t + 3/fps) for <paramref name="times"/> ascending;
    /// -1 when there is none. The frame is a little ahead of the playhead, to be on screen when it gets there.
    /// </summary>
    public static int FindFrame(ReadOnlySpan<long> times, double seconds, int fps)
    {
        if (fps <= 0 || times.IsEmpty)
        {
            return -1;
        }
        var from = (seconds + (1.0 / fps)) * 1000;
        var to = (seconds + (3.0 / fps)) * 1000;
        int low = 0, high = times.Length;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (times[middle] < from)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }
        return low < times.Length && times[low] < to ? low : -1;
    }

    /// <summary>Index of the segment that covers <paramref name="milliseconds"/>; -1 before the first.</summary>
    public static int SegmentAt(IReadOnlyList<long> starts, long milliseconds)
    {
        int low = 0, high = starts.Count - 1, found = -1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            if (starts[middle] <= milliseconds)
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

    /// <summary>
    /// The batches (numbered from 0) to have loaded with the playhead in <paramref name="segment"/>, nearest
    /// first: its own, and the next once the playhead is in the second half of its own.
    /// </summary>
    public static IReadOnlyList<int> BatchesToLoad(int segment, int segmentCount)
    {
        var batch = segment / BatchSegments;
        var batchCount = (segmentCount + BatchSegments - 1) / BatchSegments;
        var wanted = new List<int>(2) { batch };
        if (segment % BatchSegments >= BatchSegments / 2 && batch + 1 < batchCount)
        {
            wanted.Add(batch + 1);
        }
        return wanted;
    }

    /// <summary>Whether a loaded batch stays: the one under the playhead and its neighbours.</summary>
    public static bool KeepsBatch(int batch, int playheadSegment) => Math.Abs(batch - (playheadSegment / BatchSegments)) <= 1;

    /// <summary>Drops the batches far from the playhead and starts the ones it needs. Holds <see cref="_sync"/>.</summary>
    private void Plan(int segment)
    {
        foreach (var batch in _batches.Keys.Where(batch => !KeepsBatch(batch, segment)).ToList())
        {
            _batches.Remove(batch, out var dropped);
            dropped?.Cancel();
        }

        var now = Environment.TickCount64;
        foreach (var number in BatchesToLoad(segment, _segmentStarts.Length))
        {
            if (_batches.TryGetValue(number, out var existing))
            {
                if (existing.FailedAt is not { } failedAt || now - failedAt < RetryMilliseconds)
                {
                    continue;
                }
                _batches.Remove(number);
            }

            var batch = new Batch(CancellationTokenSource.CreateLinkedTokenSource(_cts.Token));
            _batches[number] = batch;
            var first = number * BatchSegments;
            var count = Math.Min(BatchSegments, _segmentStarts.Length - first);
            var token = batch.Cts.Token;
            _ = Task.Run(() => LoadAsync(number, batch, first, count, token));
        }
    }

    private async Task LoadAsync(int number, Batch batch, int first, int count, CancellationToken token)
    {
        BatchData? data = null;
        try
        {
            var frames = await _loader(first, count, token).ConfigureAwait(false);
            var times = new List<long>(frames.Count);
            var shapes = new List<DanmakuMaskShape>(frames.Count);
            foreach (var frame in frames)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    shapes.Add(DanmakuMaskShape.Parse(frame.Svg));
                    times.Add(frame.TimeMilliseconds);
                }
                catch (FormatException)
                {
                    // A frame that cannot be read leaves a gap, which keeps the previous mask on screen.
                }
            }
            data = new BatchData([.. times], [.. shapes]);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is BiliApiException or HttpRequestException or OperationCanceledException)
        {
            _log?.Invoke($"mask segments {first}..{first + count - 1} failed: {ex.Message}");
        }

        lock (_sync)
        {
            if (_disposed || !_batches.TryGetValue(number, out var current) || current != batch)
            {
                return;
            }
            if (data is null)
            {
                batch.FailedAt = Environment.TickCount64;
            }
            else
            {
                batch.Data = data;
            }
        }
    }

    private sealed record BatchData(long[] Times, DanmakuMaskShape[] Shapes);

    private sealed class Batch(CancellationTokenSource cts)
    {
        public CancellationTokenSource Cts { get; } = cts;

        public BatchData? Data { get; set; }

        /// <summary><see cref="Environment.TickCount64"/> of the failure; null while loading or loaded.</summary>
        public long? FailedAt { get; set; }

        public void Cancel()
        {
            Cts.Cancel();
            Cts.Dispose();
        }
    }
}
