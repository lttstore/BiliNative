using BiliNative.Network.Models;

namespace BiliNative.Cdn.Smoke;

/// <summary>Ordering and lookup of the chapters of a part (<see cref="VideoChapter"/>).</summary>
internal static partial class OfflineChecks
{
    private static void ChapterRules()
    {
        static VideoChapter C(double start, double end, string title = "t") => new(start, end, title, null);
        static string Show(IReadOnlyList<VideoChapter> chapters) => string.Join(' ', chapters.Select(c => $"{c.StartSeconds:0}-{c.EndSeconds:0}"));

        Check(Show(VideoChapter.Normalize([C(27, 63), C(0, 27), C(63, 101)])) == "0-27 27-63 63-101", "chapters are put in order");
        Check(Show(VideoChapter.Normalize([C(0, 27), C(27, 27), C(40, 30), C(-5, 3), C(27, 63)])) == "0-27 27-63",
            "chapters without a length or starting before the video are left out");
        Check(Show(VideoChapter.Normalize([C(0, 30), C(20, 40), C(30, 50)])) == "0-30 30-50", "a chapter reaching into the one before it is left out");
        Check(Show(VideoChapter.Normalize([C(10, 20), C(40, 50)])) == "10-20 40-50", "gaps between chapters are kept");
        Check(VideoChapter.Normalize([]).Count == 0, "no chapters stay none");

        var chapters = VideoChapter.Normalize([C(0, 27), C(27, 63), C(80, 90)]);
        Check(VideoChapter.IndexAt(chapters, 0) == 0 && VideoChapter.IndexAt(chapters, 26.9) == 0, "a time inside a chapter finds it");
        Check(VideoChapter.IndexAt(chapters, 27) == 1, "a boundary belongs to the chapter that starts there");
        Check(VideoChapter.IndexAt(chapters, 70) == -1 && VideoChapter.IndexAt(chapters, 90) == -1 && VideoChapter.IndexAt(chapters, -1) == -1,
            "a time no chapter covers finds none");
    }
}
