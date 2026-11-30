namespace BiliNative.App.Player;

/// <summary>Identifies what the player window should open.</summary>
/// <param name="Bvid">BV id of the archive.</param>
/// <param name="Cid">Part to start with; 0 means the first part.</param>
/// <param name="Title">Title shown before details load.</param>
/// <param name="Cover">Cover URL shown before playback starts.</param>
public sealed record PlayerLaunchRequest(string Bvid, long Cid = 0, string? Title = null, string? Cover = null)
{
    /// <summary>
    /// Downloaded file of the part to play instead of streaming it; details and danmaku still load online.
    /// A missing file is reported as damaged.
    /// </summary>
    public string? LocalFile { get; init; }

    /// <summary>Quality (qn) <see cref="LocalFile"/> was saved in; 0 when it is not known.</summary>
    public int LocalQuality { get; init; }

    /// <summary>
    /// Where streamed playback of the requested part starts, in seconds; 0 leaves it to the position the account
    /// last watched the video to.
    /// </summary>
    public double StartSeconds { get; init; }

    /// <summary>
    /// The part is asked for on purpose (the next or previous part), so playback stays in it even when the account
    /// last watched another part of the video. Cards name the first part without meaning it.
    /// </summary>
    public bool KeepPart { get; init; }
}
