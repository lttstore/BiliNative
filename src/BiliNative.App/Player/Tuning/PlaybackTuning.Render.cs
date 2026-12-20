using BiliNative.App.Services;

namespace BiliNative.App.Player.Tuning;

internal static partial class PlaybackTuning
{
    /// <summary>
    /// Where the renderer keeps the shaders it has compiled. Without a folder it compiles all of them again for every
    /// player and every change of renderer, which holds the first picture for some tenths of a second.
    /// </summary>
    private static readonly string ShaderCache = Directory.CreateDirectory(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BiliNative", "cache", "shaders")).FullName;

    /// <summary>
    /// Option values per tier. The power saving tier follows mpv's <c>fast</c> profile and the high tier its
    /// <c>high-quality</c> profile; the balanced tier spells out mpv's defaults so that switching back restores them.
    /// </summary>
    static partial void AddRenderOptions(List<KeyValuePair<string, string>> options)
    {
        var settings = Settings;
        var tier = PerformanceMode;
        var saving = tier == PlaybackSettings.ModePowerSaving;

        void Add(string name, string value) => options.Add(new(name, value));

        switch (tier)
        {
            case PlaybackSettings.ModePowerSaving:
                Add("scale", "bilinear");
                Add("cscale", "bilinear");
                Add("dscale", "bilinear");
                Add("scale-antiring", "0");
                Add("dither", "no");
                Add("correct-downscaling", "no");
                Add("linear-downscaling", "no");
                Add("sigmoid-upscaling", "no");
                Add("hdr-compute-peak", "no");
                Add("allow-delayed-peak-detect", "yes");
                Add("hdr-peak-percentile", "100");
                Add("hdr-contrast-recovery", "0");
                break;
            case PlaybackSettings.ModeHigh:
                Add("scale", "ewa_lanczossharp");
                Add("cscale", "ewa_lanczossharp");
                Add("dscale", "hermite");
                Add("scale-antiring", "0.6");
                Add("dither", "fruit");
                Add("correct-downscaling", "yes");
                Add("linear-downscaling", "yes");
                Add("sigmoid-upscaling", "yes");
                Add("hdr-compute-peak", "auto");
                Add("allow-delayed-peak-detect", "no");
                Add("hdr-peak-percentile", "99.995");
                Add("hdr-contrast-recovery", "0.3");
                break;
            default:
                Add("scale", "lanczos");
                Add("cscale", "lanczos");
                Add("dscale", "hermite");
                Add("scale-antiring", "0");
                Add("dither", "fruit");
                Add("correct-downscaling", "yes");
                Add("linear-downscaling", "yes");
                Add("sigmoid-upscaling", "yes");
                Add("hdr-compute-peak", "auto");
                Add("allow-delayed-peak-detect", "no");
                Add("hdr-peak-percentile", "100");
                Add("hdr-contrast-recovery", "0");
                break;
        }

        Add("dither-depth", "auto");
        Add("gpu-shader-cache-dir", ShaderCache);

        // A step is smoothed out when it is lower than the threshold: mpv's own 48 is three quarters of one 8-bit
        // value, which leaves the steps of two to five values in heavily compressed dark scenes as they are. Further
        // passes cost as much again each and take next to nothing more, so there is one.
        var deband = saving ? PlaybackSettings.DebandOff : settings.DebandLevel;
        var strong = deband == PlaybackSettings.DebandStrong;
        Add("deband", deband == PlaybackSettings.DebandOff ? "no" : "yes");
        Add("deband-iterations", "1");
        Add("deband-threshold", strong ? "200" : "100");
        Add("deband-range", strong ? "32" : "20");
        Add("deband-grain", strong ? "48" : "32");
        Add("target-colorspace-hint", settings.HdrMode == PlaybackSettings.HdrToSdr ? "no" : "auto");
    }
}
