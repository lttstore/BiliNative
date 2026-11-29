using BiliNative.Network.Models;

namespace BiliNative.App.Player.Tuning;

/// <summary>
/// The resolutions super resolution is offered at: the tiers above a picture's own that are at most
/// <see cref="MaximumScale"/> times its size and fit the display.
/// </summary>
internal static class SuperResolutionLadder
{
    /// <summary>The target that stands for the tier above whatever stream is playing.</summary>
    public const int NextTier = -1;

    /// <summary>The driver adds no detail beyond this factor.</summary>
    public const double MaximumScale = 2;

    /// <summary>A picture enlarged by less than this gains nothing.</summary>
    public const double MinimumScale = 1.05;

    /// <summary>Heights of the tiers, as the quality names count them, ascending.</summary>
    private static readonly int[] Tiers = [720, 1080, 1440, 2160];

    /// <summary>The height a quality is named after; 0 for one that is not known.</summary>
    public static int Height(int qn) => qn switch
    {
        VideoQuality.P360 => 360,
        VideoQuality.P480 => 480,
        VideoQuality.P720 or VideoQuality.P720F60 => 720,
        VideoQuality.P1080 or VideoQuality.AiRepair or VideoQuality.P1080Plus or VideoQuality.P1080F60 => 1080,
        _ => 0,
    };

    /// <summary>
    /// The height a picture of <paramref name="width"/>×<paramref name="height"/> would be named after, for a file
    /// that comes without a quality: the lowest whose 16:9 frame, upright for an upright picture, holds it. 0 for
    /// a picture that is too large to be offered super resolution.
    /// </summary>
    public static int Height(int width, int height)
    {
        var (longSide, shortSide) = width >= height ? (width, height) : (height, width);
        if (shortSide <= 0)
        {
            return 0;
        }
        foreach (var named in (ReadOnlySpan<int>)[360, 480, 720, 1080, 1440])
        {
            // Encoders round the sides up to whole blocks.
            if (shortSide <= named + 8 && longSide <= named * 16 / 9 + 16)
            {
                return named;
            }
        }
        return 0;
    }

    /// <summary>
    /// Whether a video whose best playable quality is <paramref name="qn"/> is offered super resolution: not one
    /// that is 4K or more already, nor an HDR one, which the driver does not take.
    /// </summary>
    public static bool IsEligible(int qn) => Height(qn) > 0;

    /// <summary>
    /// The tiers offered for a picture of <paramref name="height"/> on a display whose shorter side is
    /// <paramref name="displayLimit"/> pixels, ascending.
    /// </summary>
    public static IReadOnlyList<int> Targets(int height, int displayLimit) =>
        height <= 0 ? [] : [.. Tiers.Where(t => t > height && t <= height * MaximumScale && t <= displayLimit)];

    /// <summary>
    /// The tier to use where <paramref name="wanted"/> was chosen for another picture: the highest one offered that
    /// is no higher, else the lowest one offered; 0 when none is.
    /// </summary>
    public static int Nearest(int wanted, int height, int displayLimit)
    {
        var targets = Targets(height, displayLimit);
        return targets.Count == 0 ? 0 : targets.Where(t => t <= wanted).DefaultIfEmpty(targets[0]).Max();
    }

    /// <summary>
    /// The factor that takes a decoded picture of <paramref name="width"/>×<paramref name="height"/> to
    /// <paramref name="target"/>; 0 for none. A tier is a 16:9 frame of its height, upright for an upright picture,
    /// that the picture is fitted into, as the quality names have it.
    /// </summary>
    public static double Scale(int target, int width, int height, int displayLimit)
    {
        double Fit(int tier)
        {
            var (longSide, shortSide) = (tier * 16.0 / 9, (double)tier);
            return width >= height
                ? Math.Min(longSide / width, shortSide / height)
                : Math.Min(shortSide / width, longSide / height);
        }

        var allowed = Tiers.Where(t => t <= displayLimit);
        if (target == NextTier)
        {
            return allowed.Select(Fit).FirstOrDefault(s => s is >= MinimumScale and <= MaximumScale + 0.001);
        }
        var tier = allowed.Where(t => t <= target).DefaultIfEmpty(0).Max();
        return tier == 0 ? 0 : Math.Min(MaximumScale, Fit(tier)) is var scale && scale >= MinimumScale ? scale : 0;
    }
}
