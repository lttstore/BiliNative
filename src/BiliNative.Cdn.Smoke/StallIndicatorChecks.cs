using BiliNative.Network.Playback;

namespace BiliNative.Cdn.Smoke;

/// <summary>When the 「正在加载」 status shows (<see cref="PlaybackStallIndicator"/>).</summary>
internal static partial class OfflineChecks
{
    private static void StallIndicatorRules()
    {
        // Playing a started video, nothing in the way.
        var playing = new PlaybackStallInput(
            FirstFrameShown: true, Paused: false, Ended: false, EmptyBuffer: false, Reloading: false, Seeking: false, CoreIdle: false);
        var delay = (long)PlaybackStallIndicator.Delay.TotalMilliseconds;

        var indicator = new PlaybackStallIndicator();
        Check(indicator.Update(0, playing) == PlaybackStallCause.None, "smooth playback shows nothing");

        // Opening a video: the cover is on screen, whatever the player reports.
        var opening = playing with { FirstFrameShown = false, EmptyBuffer = true, Reloading = true, Seeking = true, CoreIdle = true };
        Check(indicator.Update(0, opening) == PlaybackStallCause.None && indicator.Update(10_000, opening) == PlaybackStallCause.None,
            "nothing shows before the first frame, however long it takes");
        Check(indicator.Update(10_100, playing) == PlaybackStallCause.None, "nor right after the first frame");

        foreach (var (name, input, cause) in new[]
        {
            ("an empty buffer", playing with { EmptyBuffer = true, CoreIdle = true }, PlaybackStallCause.EmptyBuffer),
            ("a seek without a frame", playing with { Seeking = true, CoreIdle = true }, PlaybackStallCause.Seek),
            ("a reloaded stream without a frame", playing with { Reloading = true, CoreIdle = true }, PlaybackStallCause.Reload),
            ("an idle core alone", playing with { CoreIdle = true }, PlaybackStallCause.Idle),
        })
        {
            indicator = new PlaybackStallIndicator();
            indicator.Update(0, playing);
            Check(indicator.Update(1000, input) == PlaybackStallCause.None && indicator.Update(1000 + delay - 1, input) == PlaybackStallCause.None,
                $"{name} shows nothing for the first {delay} ms");
            Check(indicator.Update(1000 + delay, input) == cause && indicator.Current == cause, $"{name} shows from {delay} ms on");
            Check(indicator.Update(1000 + delay + 50, playing) == PlaybackStallCause.None, $"{name} ends when playback runs again");
        }

        indicator = new PlaybackStallIndicator();
        var seeking = playing with { Seeking = true, CoreIdle = true };
        indicator.Update(0, seeking);
        indicator.Update(delay - 100, playing);
        Check(indicator.Update(delay + 100, playing) == PlaybackStallCause.None, "a seek shorter than the delay shows nothing");
        Check(indicator.Update(delay + 200, seeking) == PlaybackStallCause.None, "and the next wait counts from its own start");

        indicator = new PlaybackStallIndicator();
        indicator.Update(0, seeking);
        indicator.Update(300, playing with { CoreIdle = true });
        Check(indicator.Update(delay, playing with { EmptyBuffer = true, CoreIdle = true }) == PlaybackStallCause.EmptyBuffer,
            "a wait that passes from a seek to an empty buffer counts as one");

        indicator = new PlaybackStallIndicator();
        var paused = playing with { Paused = true, EmptyBuffer = true, CoreIdle = true };
        indicator.Update(0, paused);
        Check(indicator.Update(5000, paused) == PlaybackStallCause.None, "a paused video shows nothing");
        var resumed = paused with { Paused = false };
        Check(indicator.Update(5100, resumed) == PlaybackStallCause.None && indicator.Update(5100 + delay, resumed) == PlaybackStallCause.EmptyBuffer,
            "after resuming, the delay counts from the resume");

        indicator = new PlaybackStallIndicator();
        var stalled = playing with { EmptyBuffer = true, CoreIdle = true };
        indicator.Update(0, stalled);
        indicator.Update(delay, stalled);
        Check(indicator.Update(delay + 100, stalled with { Paused = true }) == PlaybackStallCause.None, "pausing during a wait hides the status");

        indicator = new PlaybackStallIndicator();
        var ended = playing with { Ended = true, CoreIdle = true };
        indicator.Update(0, ended);
        Check(indicator.Update(5000, ended) == PlaybackStallCause.None, "the end of the video shows nothing");

        indicator = new PlaybackStallIndicator();
        indicator.Update(0, stalled);
        indicator.Update(delay, stalled);
        indicator.Reset();
        Check(indicator.Current == PlaybackStallCause.None && indicator.Update(delay + 100, stalled) == PlaybackStallCause.None,
            "another video starts without a wait under way");

        Check(PlaybackStallIndicator.FormatRate(0) == "0 KB/s", "rate: 0 → 0 KB/s");
        Check(PlaybackStallIndicator.FormatRate(512 * 1024) == "512 KB/s", "rate: 512 KB/s");
        Check(PlaybackStallIndicator.FormatRate(1023.4 * 1024) == "1023 KB/s", "rate: just under 1 MB/s stays in KB/s");
        Check(PlaybackStallIndicator.FormatRate(1023.8 * 1024) == "1.0 MB/s", "rate: a value that would round to 1024 KB/s reads 1.0 MB/s");
        Check(PlaybackStallIndicator.FormatRate(2.44 * 1024 * 1024) == "2.4 MB/s", "rate: 2.4 MB/s");
        Check(PlaybackStallIndicator.FormatRate(-1) == "0 KB/s", "rate: a negative rate reads 0 KB/s");
    }
}
