namespace BiliNative.App.Player;

/// <summary>What the offline cache dialog asks to download.</summary>
/// <param name="Bvid">Archive the parts belong to.</param>
/// <param name="Qn">Video quality number; null when <paramref name="AudioOnly"/> is set.</param>
/// <param name="AudioOnly">Download the audio stream only.</param>
/// <param name="Cids">Selected parts that are not cached yet.</param>
public sealed record OfflineCacheSelection(string Bvid, int? Qn, bool AudioOnly, IReadOnlyList<long> Cids);

/// <summary>Quality names used by the offline cache dialog (client built-in table, differs from the player menu).</summary>
public static class OfflineQualityNames
{
    public static string Get(int qn) => qn switch
    {
        127 => "8K 超高清",
        126 => "杜比视界",
        125 => "HDR 真彩",
        122 => "SDR 增强",
        120 => "4K 超清",
        116 => "1080P 60帧",
        112 => "1080P 高码率",
        100 => "智能修复",
        80 => "1080P 高清",
        74 or 64 or 48 => "720P 高清",
        32 => "480P 清晰",
        16 or 15 => "360P 流畅",
        _ => qn.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    public static bool NeedVip(int qn) => qn is 127 or 126 or 125 or 122 or 120 or 116 or 112 or 100;
}
