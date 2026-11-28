using BiliNative.Network.Playback;

namespace BiliNative.Cdn.Smoke;

/// <summary>Where an opened part starts (<see cref="PlaybackResume"/>).</summary>
internal static partial class OfflineChecks
{
    private static void ResumeRules()
    {
        const long Part = 100, Other = 200;
        const double Duration = 600;
        static ResumePlan Plan(ResumeAction action, long cid, double start) => new(action, cid, start);

        Check(PlaybackResume.Decide(0, false, Part, Part, 260_000, Duration) == Plan(ResumeAction.Resume, Part, 260),
            "the position of this part is resumed");
        Check(PlaybackResume.Decide(0, true, Part, Part, 260_000, Duration) == Plan(ResumeAction.Resume, Part, 260),
            "also when the part was asked for on purpose");
        Check(PlaybackResume.Decide(0, false, Part, 0, 260_000, Duration) == Plan(ResumeAction.Resume, Part, 260),
            "a position without a part counts for the part being opened");
        Check(PlaybackResume.Decide(0, false, Part, Other, 260_000, Duration) == Plan(ResumeAction.SwitchPart, Other, 0),
            "a position in another part moves to that part");
        Check(PlaybackResume.Decide(0, true, Part, Other, 260_000, Duration) == Plan(ResumeAction.FromStart, Part, 0),
            "unless the part was asked for on purpose, which then plays from its start");
        Check(PlaybackResume.Decide(0, false, Part, Part, 0, Duration) == Plan(ResumeAction.FromStart, Part, 0),
            "no position (never watched, or watched to the end) plays from the start");
        Check(PlaybackResume.Decide(0, false, Part, Other, 0, Duration) == Plan(ResumeAction.FromStart, Part, 0),
            "and does not move to another part");
        Check(PlaybackResume.Decide(0, false, Part, Part, 4_900, Duration) == Plan(ResumeAction.FromStart, Part, 0)
            && PlaybackResume.Decide(0, false, Part, Part, 5_000, Duration) == Plan(ResumeAction.Resume, Part, 5),
            "a position in the first 5 seconds plays from the start");
        Check(PlaybackResume.Decide(0, false, Part, Part, 595_100, Duration) == Plan(ResumeAction.FromStart, Part, 0)
            && PlaybackResume.Decide(0, false, Part, Part, 595_000, Duration) == Plan(ResumeAction.Resume, Part, 595),
            "a position in the last 5 seconds plays from the start");
        Check(PlaybackResume.Decide(0, false, Part, Part, 595_100, 0) == Plan(ResumeAction.Resume, Part, 595.1),
            "an unknown length leaves the end unchecked");
        Check(PlaybackResume.Decide(42, false, Part, Part, 260_000, Duration) == Plan(ResumeAction.FromRequest, Part, 42)
            && PlaybackResume.Decide(42, false, Part, Other, 260_000, Duration) == Plan(ResumeAction.FromRequest, Part, 42),
            "a start position of the request wins over the remembered one");
    }
}
