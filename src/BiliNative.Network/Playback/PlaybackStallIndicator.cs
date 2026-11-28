namespace BiliNative.Network.Playback;

/// <summary>Why playback that should be running stands still.</summary>
public enum PlaybackStallCause
{
    None,

    /// <summary>The player waits on an empty buffer.</summary>
    EmptyBuffer,

    /// <summary>A stream is being loaded again (another CDN node, a fresh address) and has shown no frame yet.</summary>
    Reload,

    /// <summary>A seek has shown no frame yet.</summary>
    Seek,

    /// <summary>None of the above, yet the playback core reports that it is not playing.</summary>
    Idle,
}

/// <summary>What the player reports about itself at one moment.</summary>
/// <param name="FirstFrameShown">The opened video has shown a frame; before that its cover is on screen.</param>
/// <param name="Paused">Playback is paused by the user.</param>
/// <param name="Ended">Playback stands at the end of the video.</param>
/// <param name="EmptyBuffer">The player waits on an empty buffer.</param>
/// <param name="Reloading">A stream was loaded again and has shown no frame yet.</param>
/// <param name="Seeking">A seek is under way.</param>
/// <param name="CoreIdle">The playback core is not playing, for whatever reason.</param>
public readonly record struct PlaybackStallInput(
    bool FirstFrameShown, bool Paused, bool Ended, bool EmptyBuffer, bool Reloading, bool Seeking, bool CoreIdle);

/// <summary>
/// Decides when the 「正在加载」 status belongs on the picture: once the opened video has shown a frame and playback
/// is meant to run, a wait that has lasted <see cref="Delay"/> shows it, and it stays until playback runs again.
/// Opening a video never shows it; the cover is on screen then.
/// </summary>
public sealed class PlaybackStallIndicator
{
    /// <summary>How long playback must stand still before the status shows, so that an ordinary seek does not flash it.</summary>
    public static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(400);

    private long? _waitingSince;

    /// <summary>The cause shown at the last <see cref="Update"/>; <see cref="PlaybackStallCause.None"/> while nothing shows.</summary>
    public PlaybackStallCause Current { get; private set; }

    /// <summary>Forgets a wait under way, for another video.</summary>
    public void Reset()
    {
        _waitingSince = null;
        Current = PlaybackStallCause.None;
    }

    /// <summary>Takes the state of the player at <paramref name="nowMilliseconds"/> and returns the cause to show, if any.</summary>
    public PlaybackStallCause Update(long nowMilliseconds, in PlaybackStallInput input)
    {
        var cause = !input.FirstFrameShown || input.Paused || input.Ended ? PlaybackStallCause.None
            : input.EmptyBuffer ? PlaybackStallCause.EmptyBuffer
            : input.Reloading ? PlaybackStallCause.Reload
            : input.Seeking ? PlaybackStallCause.Seek
            : input.CoreIdle ? PlaybackStallCause.Idle
            : PlaybackStallCause.None;
        if (cause == PlaybackStallCause.None)
        {
            _waitingSince = null;
            return Current = PlaybackStallCause.None;
        }
        // One wait may pass through several causes (a seek, then an empty buffer); the delay counts from its start.
        _waitingSince ??= nowMilliseconds;
        return Current = nowMilliseconds - _waitingSince.Value >= Delay.TotalMilliseconds ? cause : PlaybackStallCause.None;
    }

    /// <summary>A download rate as shown under the status: 「512 KB/s」 below 1 MB/s, 「2.4 MB/s」 from there on.</summary>
    public static string FormatRate(double bytesPerSecond)
    {
        var kilobytes = Math.Max(0, bytesPerSecond) / 1024;
        return kilobytes < 1023.5
            ? FormattableString.Invariant($"{kilobytes:0} KB/s")
            : FormattableString.Invariant($"{kilobytes / 1024:0.0} MB/s");
    }
}
