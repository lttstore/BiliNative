using BiliNative.App.Player;
using BiliNative.Network.Models;

/// <summary>Offline checks of the danmaku layout of the app (its source is linked into this project).</summary>
internal static class DanmakuLayoutChecks
{
    private const int StageWidth = 1092;
    private const int StageHeight = 614;

    private static readonly DanmakuStyle Before = new(0.9, 0.5, 8, 0.7, AvoidSubtitle: false);
    private static readonly DanmakuStyle After = new(1.4, 1.0, 16 / 3.0, 0.3, AvoidSubtitle: false);

    private static int s_failed;

    public static void Run()
    {
        s_failed = 0;
        var items = Synthetic(600, perSecond: 25);
        var change = 120.0;
        var single = Layout(items, [new(double.NegativeInfinity, Before)]);
        var changed = Layout(items, [new(double.NegativeInfinity, Before), new(change, After)]);

        var kept = single.Where(p => p.Start < change).ToList();
        var keptChanged = changed.Where(p => p.Start < change).ToList();
        Check(kept.SequenceEqual(keptChanged), $"danmaku before the change keep their placement ({kept.Count} vs {keptChanged.Count})");

        var later = changed.Where(p => p.Start >= change && p.Kind != DanmakuKind.Advanced).ToList();
        Check(later.Count > 0 && later.All(p => p.Opacity == After.Opacity), "danmaku from the change on take the new opacity");
        Check(later.Where(p => p.Kind == DanmakuKind.Scroll).All(p => Math.Abs(p.Duration - After.ScrollSeconds) < 1e-9), "scrolling danmaku from the change on take the new speed");
        Check(later.All(p => Math.Abs((p.FontSize / After.FontScale) - Math.Round(p.FontSize / After.FontScale)) < 1e-9 && p.FontSize > 25 * Before.FontScale),
            "danmaku from the change on take the new font size");

        var overlaps = CountOverlaps(single, change - 20, change + 20);
        Check(overlaps == 0, $"no scrolling or fixed danmaku overlap in one style ({overlaps} overlaps)");
        overlaps = CountOverlaps(changed, change - 20, change + 20);
        Check(overlaps == 0, $"no scrolling or fixed danmaku overlap around the change ({overlaps} overlaps)");
        var reverseChange = Layout(items, [new(double.NegativeInfinity, After), new(change, Before)]);
        overlaps = CountOverlaps(reverseChange, change - 20, change + 20);
        Check(overlaps == 0, $"no overlap when the font gets smaller and the area shrinks ({overlaps} overlaps)");

        var avoiding = Layout(items, [new(double.NegativeInfinity, Before with { AreaFraction = 1 }), new(change, Before with { AreaFraction = 1, AvoidSubtitle = true })]);
        var reserve = StageHeight * (1 - DanmakuLayout.SubtitleReserve);
        var intruders = avoiding.Count(p => p.Start >= change && p.Kind != DanmakuKind.Advanced && BoxBottom(p) > reserve + 0.01);
        Check(intruders == 0, $"with 防挡字幕 no danmaku reaches into the bottom 15% ({intruders} do)");
        var bottoms = avoiding.Where(p => p.Start >= change && p.Kind == DanmakuKind.Fixed && p.Y > StageHeight / 2.0).ToList();
        Check(bottoms.Count > 0 && bottoms.Max(BoxBottom) > reserve - 25, "bottom danmaku stack up from the top of the reserved band");
        overlaps = CountOverlaps(avoiding, change - 20, change + 20);
        Check(overlaps == 0, $"no overlap when 防挡字幕 is turned on ({overlaps} overlaps)");
        var withoutReserve = Layout(items, [new(double.NegativeInfinity, Before with { AreaFraction = 1 })]);
        Check(withoutReserve.Any(p => BoxBottom(p) > reserve + 0.01), "without 防挡字幕 danmaku use the bottom of the video");

        var area = Layout(items, [new(double.NegativeInfinity, Before with { AreaFraction = 0.25, AvoidSubtitle = true })]);
        Check(area.Where(p => p.Kind == DanmakuKind.Scroll).All(p => BoxBottom(p) <= (StageHeight * 0.25) + 0.01), "the display area still limits danmaku when it is smaller than the reserve leaves");
        if (s_failed > 0)
        {
            throw new InvalidOperationException($"{s_failed} layout check(s) failed.");
        }
    }

    private static List<DanmakuPlacement> Layout(List<DanmakuItem> items, DanmakuStyleChange[] styles)
    {
        var result = DanmakuLayout.Build(items, new DanmakuLayoutOptions(StageWidth, StageHeight, styles, false, false, false, false));
        var placements = new List<DanmakuPlacement>(result.Count);
        for (var i = 0; i < result.BucketCount; i++)
        {
            foreach (var placement in result.Bucket(i))
            {
                placements.Add(placement);
            }
        }
        return placements;
    }

    private static double BoxTop(DanmakuPlacement p) => p.Y - (p.FontSize * (DanmakuLayout.LineHeight - DanmakuLayout.CellPerEm) / 2);

    private static double BoxBottom(DanmakuPlacement p) => BoxTop(p) + (p.FontSize * DanmakuLayout.LineHeight);

    /// <summary>Pairs of danmaku of one kind and direction that cover the same spot at the same time, sampled every 50 ms.</summary>
    private static int CountOverlaps(List<DanmakuPlacement> placements, double from, double to)
    {
        var window = placements.Where(p => p.Kind != DanmakuKind.Advanced && p.End > from && p.Start < to).ToList();
        var overlaps = 0;
        for (var i = 0; i < window.Count; i++)
        {
            for (var j = i + 1; j < window.Count; j++)
            {
                var (a, b) = (window[i], window[j]);
                if (a.Kind != b.Kind || Math.Sign(a.ToX - a.X) != Math.Sign(b.ToX - b.X))
                {
                    continue;
                }
                if (a.Kind == DanmakuKind.Fixed && a.Text[0] != b.Text[0])
                {
                    continue;
                }
                if (BoxTop(a) >= BoxBottom(b) - 0.01 || BoxTop(b) >= BoxBottom(a) - 0.01)
                {
                    continue;
                }
                var start = Math.Max(a.Start, b.Start);
                var end = Math.Min(a.End, b.End);
                if (start >= end)
                {
                    continue;
                }
                if (a.Kind == DanmakuKind.Fixed)
                {
                    Console.WriteLine($"    fixed overlap {a.Start:0.00}/{b.Start:0.00} y {BoxTop(a):0.0}..{BoxBottom(a):0.0} / {BoxTop(b):0.0}..{BoxBottom(b):0.0}");
                    overlaps++;
                    continue;
                }
                for (var t = start; t < end; t += 0.05)
                {
                    var (al, ar) = Span(a, t);
                    var (bl, br) = Span(b, t);
                    var visible = (ar > 0 && al < StageWidth) && (br > 0 && bl < StageWidth);
                    if (visible && al < br - 0.5 && bl < ar - 0.5)
                    {
                        Console.WriteLine($"    scroll overlap {a.Start:0.00}/{b.Start:0.00} at {t:0.00} y {BoxTop(a):0.0}..{BoxBottom(a):0.0} / {BoxTop(b):0.0}..{BoxBottom(b):0.0} dur {a.Duration:0.0}/{b.Duration:0.0}");
                        overlaps++;
                        break;
                    }
                }
            }
        }
        return overlaps;
    }

    /// <summary>Horizontal extent of a scrolling danmaku at <paramref name="t"/>; its width is how far it travels past the edge.</summary>
    private static (double Left, double Right) Span(DanmakuPlacement p, double t)
    {
        var width = p.ToX < p.X ? -p.ToX : -p.X;
        var x = p.X + ((p.ToX - p.X) * (t - p.Start) / p.Duration);
        return (x, x + width);
    }

    private static List<DanmakuItem> Synthetic(int seconds, int perSecond)
    {
        string[] phrases = ["前方高能", "哈哈哈哈哈哈", "这也太强了吧", "awsl", "2333333", "下次一定", "这个镜头我能看一百遍"];
        var random = new Random(7);
        var items = new List<DanmakuItem>();
        for (var i = 0; i < seconds * perSecond; i++)
        {
            var roll = random.Next(100);
            var mode = roll < 80 ? DanmakuMode.Scroll : roll < 88 ? DanmakuMode.Top : roll < 96 ? DanmakuMode.Bottom : DanmakuMode.Reverse;
            items.Add(new DanmakuItem
            {
                Id = i + 1,
                ProgressMilliseconds = (int)((long)i * 1000 / perSecond),
                Mode = mode,
                FontSize = roll % 10 == 0 ? 18 : 25,
                // The first character tells top from bottom danmaku, which may overlap each other.
                Content = (mode == DanmakuMode.Bottom ? "底" : "顶") + phrases[random.Next(phrases.Length)],
            });
        }
        return items;
    }

    private static void Check(bool condition, string description)
    {
        Console.WriteLine($"  {(condition ? "ok  " : "FAIL")} {description}");
        if (!condition)
        {
            s_failed++;
        }
    }
}
