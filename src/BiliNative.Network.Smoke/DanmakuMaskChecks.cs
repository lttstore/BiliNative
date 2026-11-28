using BiliNative.App.Player;
using BiliNative.Network.Models;

/// <summary>Offline checks of the mask timeline of the app (its source is linked into this project).</summary>
internal static class DanmakuMaskChecks
{
    private const string Svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 320 180\"><path d=\"M0 0 L320 0 L320 180 L0 180 Z\"/></svg>";
    private const int Batch = DanmakuMaskTimeline.BatchSegments;

    private static int s_failed;

    public static async Task RunAsync()
    {
        s_failed = 0;
        CheckFrameSelection();
        CheckBatchPlan();
        await CheckTimelineAsync();
        await CheckFailureAsync();
        if (s_failed > 0)
        {
            throw new InvalidOperationException($"{s_failed} mask check(s) failed.");
        }
    }

    private static void CheckFrameSelection()
    {
        // 30 fps: the window for t = 1.0 s is [1033.3, 1100) ms.
        long[] times = [0, 33, 67, 100, 1000, 1033, 1067, 1100, 1133, 2000];
        Check(DanmakuMaskTimeline.FindFrame(times, 1.0, 30) == 6, "the first frame inside [t + 1/fps, t + 3/fps) is chosen");
        Check(DanmakuMaskTimeline.FindFrame(times, 0.0, 30) == 2, "a frame ahead of t by 1/fps or more is chosen over the one at t");
        Check(DanmakuMaskTimeline.FindFrame(times, 1.07, 30) == 8, "the window moves with t");
        Check(DanmakuMaskTimeline.FindFrame(times, 1.5, 30) == -1, "no frame in the window gives no choice");
        Check(DanmakuMaskTimeline.FindFrame(times, 5.0, 30) == -1, "a time after the last frame gives no choice");
        Check(DanmakuMaskTimeline.FindFrame([], 0, 30) == -1, "no frames give no choice");
        Check(DanmakuMaskTimeline.FindFrame(times, 1.0, 0) == -1, "a frame rate of zero gives no choice");

        // 10 fps: the window for t = 1.0 s is [1100, 1300) ms.
        long[] coarse = [900, 1000, 1100, 1200, 1300];
        Check(DanmakuMaskTimeline.FindFrame(coarse, 1.0, 10) == 2, "a lower frame rate widens the window");
        Check(DanmakuMaskTimeline.FindFrame(coarse, 1.0, 30) == -1, "the same times miss a 30 fps window");
        Check(DanmakuMaskTimeline.FindFrame(coarse, 1.0, 60) == -1, "the same times miss a 60 fps window");
        Check(DanmakuMaskTimeline.FindFrame([1017, 1033, 1050], 1.0, 60) == 0, "a higher frame rate narrows the window");
    }

    private static void CheckBatchPlan()
    {
        Check(Same(DanmakuMaskTimeline.BatchesToLoad(0, 100), [0]), "the first half of a batch loads only that batch");
        Check(Same(DanmakuMaskTimeline.BatchesToLoad((Batch / 2) - 1, 100), [0]), "just before the middle of a batch loads only that batch");
        Check(Same(DanmakuMaskTimeline.BatchesToLoad(Batch / 2, 100), [0, 1]), "the second half also loads the next batch");
        Check(Same(DanmakuMaskTimeline.BatchesToLoad((3 * Batch) + 5, 100), [3]), "a seek loads the batch at the new playhead");
        Check(Same(DanmakuMaskTimeline.BatchesToLoad(Batch - 1, Batch), [0]), "the last batch has no next one");
        Check(Same(DanmakuMaskTimeline.BatchesToLoad(Batch + 1, Batch + 3), [1]), "a short last batch is loaded from its start");
        Check(DanmakuMaskTimeline.KeepsBatch(2, 2 * Batch), "the batch under the playhead stays");
        Check(DanmakuMaskTimeline.KeepsBatch(1, 2 * Batch) && DanmakuMaskTimeline.KeepsBatch(3, 2 * Batch), "its neighbours stay");
        Check(!DanmakuMaskTimeline.KeepsBatch(0, 2 * Batch) && !DanmakuMaskTimeline.KeepsBatch(4, 2 * Batch), "farther batches are dropped");
    }

    private static async Task CheckTimelineAsync()
    {
        const int segmentCount = (Batch * 3) + 4;
        long[] starts = [.. Enumerable.Range(0, segmentCount).Select(static i => i * 10000L)];
        var requests = new List<(int First, int Count)>();

        // Frames every 100 ms; segment 5 has none.
        Task<IReadOnlyList<DanmakuMaskFrame>> Load(int first, int count, CancellationToken token)
        {
            lock (requests)
            {
                requests.Add((first, count));
            }
            var frames = new List<DanmakuMaskFrame>();
            for (var segment = first; segment < first + count; segment++)
            {
                if (segment == 5)
                {
                    continue;
                }
                for (var ms = starts[segment]; ms < starts[segment] + 10000; ms += 100)
                {
                    frames.Add(new DanmakuMaskFrame(ms, Svg));
                }
            }
            return Task.FromResult<IReadOnlyList<DanmakuMaskFrame>>(frames);
        }

        using var timeline = new DanmakuMaskTimeline(starts, 10, Load);

        Check(timeline.FrameAt(0.0) is null, "no mask until the first batch has arrived");
        var first = await WaitForAsync(() => timeline.FrameAt(0.01));
        Check(first is { TimeMilliseconds: 200 } && first.Value.Shape.ViewBox.Width == 320, "the first batch gives the frame ahead of the playhead");
        Check(Snapshot(requests).SequenceEqual([(0, Batch)]), "one request covers a whole batch");
        Check(timeline.FrameAt(0.12)?.TimeMilliseconds == 300, "the frame moves on with the playhead");

        Check(timeline.FrameAt(45.01)?.TimeMilliseconds == 45200, "the frame is taken from the segment under the playhead");
        Check(timeline.FrameAt(55.0)?.TimeMilliseconds == 45200, "the previous frame stays while the loaded segment has none for the time");
        Check(timeline.FrameAt(59.95)?.TimeMilliseconds == 60100, "a frame at the start of the next segment is found");

        var far = await WaitForAsync(() => timeline.FrameAt(500.01), expected: 500200);
        Check(far is { TimeMilliseconds: 500200 }, "a seek into an unloaded area loads it");
        Check(Snapshot(requests).Contains((2 * Batch, Batch)), "the batch of the seek target is requested");
        Check(timeline.FrameAt(0.0) is null, "the batch left behind is dropped and has no mask");
        Check(await WaitForAsync(() => timeline.FrameAt(0.01)) is { TimeMilliseconds: 200 }, "seeking back loads it again");

        // A playhead in the second half of a batch asks for the next one as well.
        timeline.FrameAt((2 * Batch * 10) + (Batch * 10 / 2) + 5);
        Check(await WaitUntilAsync(() => Snapshot(requests).Contains((3 * Batch, segmentCount - (3 * Batch)))), "the next batch is requested in the second half");
    }

    private static async Task CheckFailureAsync()
    {
        var calls = 0;
        Task<IReadOnlyList<DanmakuMaskFrame>> Load(int first, int count, CancellationToken token)
        {
            Interlocked.Increment(ref calls);
            return Task.FromException<IReadOnlyList<DanmakuMaskFrame>>(new HttpRequestException("offline"));
        }

        var messages = new List<string>();
        using var timeline = new DanmakuMaskTimeline([0, 10000], 30, Load, messages.Add);
        timeline.FrameAt(0.0);
        await WaitUntilAsync(() => Volatile.Read(ref calls) == 1 && messages.Count == 1);
        await Task.Delay(100);
        Check(timeline.FrameAt(0.0) is null && Volatile.Read(ref calls) == 1, "a failed batch gives no mask and is not requested again at once");
        Check(messages.Count == 1, "a failure is logged once");

        timeline.Dispose();
        Check(timeline.FrameAt(0.0) is null, "a disposed timeline has no mask");
    }

    private static List<(int First, int Count)> Snapshot(List<(int First, int Count)> requests)
    {
        lock (requests)
        {
            return [.. requests];
        }
    }

    private static async Task<DanmakuMaskPicture?> WaitForAsync(Func<DanmakuMaskPicture?> read, long? expected = null)
    {
        for (var i = 0; i < 300; i++)
        {
            if (read() is { } picture && (expected is null || picture.TimeMilliseconds == expected))
            {
                return picture;
            }
            await Task.Delay(10);
        }
        return null;
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 300; i++)
        {
            if (condition())
            {
                return true;
            }
            await Task.Delay(10);
        }
        return false;
    }

    private static bool Same(IReadOnlyList<int> actual, int[] expected) => actual.SequenceEqual(expected);

    private static void Check(bool condition, string description)
    {
        Console.WriteLine($"  {(condition ? "ok  " : "FAIL")} {description}");
        if (!condition)
        {
            s_failed++;
        }
    }
}
