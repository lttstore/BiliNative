namespace BiliNative.Network.Playback;

/// <summary>Where the playback of an opened part starts.</summary>
public enum ResumeAction
{
    /// <summary>At the beginning.</summary>
    FromStart,

    /// <summary>At the position the request asked for.</summary>
    FromRequest,

    /// <summary>At the position the account last watched this part to.</summary>
    Resume,

    /// <summary>In another part of the video, the one the account last watched; the position is decided there.</summary>
    SwitchPart,
}

/// <param name="Cid">The part to play.</param>
/// <param name="StartSeconds">Where it starts; 0 for <see cref="ResumeAction.SwitchPart"/>.</param>
public readonly record struct ResumePlan(ResumeAction Action, long Cid, double StartSeconds);

/// <summary>
/// Decides, once per opened video, where playback starts from the position the server remembers for the account
/// (<c>last_play_time</c> and <c>last_play_cid</c> of the play URL).
/// </summary>
public static class PlaybackResume
{
    /// <summary>
    /// A remembered position this close to the beginning or the end of the part is not worth resuming at; the part
    /// then plays from its beginning.
    /// </summary>
    public const double EdgeSeconds = 5;

    /// <param name="requestedStartSeconds">The start position the request carries; 0 when it has none.</param>
    /// <param name="partChosen">The request names the part on purpose (the next part, a part picked from a list).</param>
    /// <param name="cid">The part about to play.</param>
    /// <param name="lastCid">The part the account last watched; 0 when unknown.</param>
    /// <param name="lastMilliseconds">Where in that part; 0 when it was never watched or watched to the end.</param>
    /// <param name="durationSeconds">Length of the part about to play; 0 when unknown.</param>
    public static ResumePlan Decide(
        double requestedStartSeconds, bool partChosen, long cid, long lastCid, long lastMilliseconds, double durationSeconds)
    {
        if (requestedStartSeconds > 0)
        {
            return new ResumePlan(ResumeAction.FromRequest, cid, requestedStartSeconds);
        }
        if (lastMilliseconds <= 0)
        {
            return new ResumePlan(ResumeAction.FromStart, cid, 0);
        }
        if (lastCid != 0 && lastCid != cid)
        {
            return partChosen ? new ResumePlan(ResumeAction.FromStart, cid, 0) : new ResumePlan(ResumeAction.SwitchPart, lastCid, 0);
        }
        var seconds = lastMilliseconds / 1000.0;
        return seconds < EdgeSeconds || (durationSeconds > 0 && seconds > durationSeconds - EdgeSeconds)
            ? new ResumePlan(ResumeAction.FromStart, cid, 0)
            : new ResumePlan(ResumeAction.Resume, cid, seconds);
    }
}
