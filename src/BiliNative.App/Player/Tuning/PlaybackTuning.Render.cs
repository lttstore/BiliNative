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

    /// <summary>The shaders the app brings along for the renderer to load.</summary>
    private static readonly string Shaders = Path.Combine(AppContext.BaseDirectory, "Assets", "Shaders");

    /// <summary>
    /// Option values per tier. The power saving tier follows mpv's <c>fast</c> profile and the high tier its
    /// <c>high-quality</c> profile; the balanced tier spells out mpv's defaults so that switching back restores them.
    /// </summary>
    static partial void AddRenderOptions(List<KeyValuePair<string, string>> options, bool hdr)
    {
        var settings = Settings;
        var tier = PerformanceMode;
        var saving = tier == PlaybackSettings.ModePowerSaving;

        void Add(string name, string value) => options.Add(new(name, value));

        static string Amount(string setting, string light, string strong) => setting switch
        {
            PlaybackSettings.AmountLight => light,
            PlaybackSettings.AmountStrong => strong,
            _ => "0",
        };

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

        // Debanding, sharpening and grain are the app's own shaders. Their amounts are in the code values of an
        // SDR picture, so HDR video keeps the renderer's debanding and goes without the other two.
        var deband = saving ? PlaybackSettings.DebandOff : settings.DebandLevel;
        var strong = deband == PlaybackSettings.DebandStrong;
        var sharpen = saving || hdr ? PlaybackSettings.AmountOff : settings.Sharpen;
        var grain = saving || hdr ? PlaybackSettings.AmountOff : settings.Grain;
        var shaders = new List<string>();
        var amounts = new List<string>();
        if (deband != PlaybackSettings.DebandOff && !hdr)
        {
            shaders.Add(Path.Combine(Shaders, "deband.glsl"));
            // The step that still counts as banding, in code values; twice that in the dark.
            amounts.Add(strong ? "strength=5" : "strength=3");
        }
        if (sharpen != PlaybackSettings.AmountOff || grain != PlaybackSettings.AmountOff)
        {
            shaders.Add(Path.Combine(Shaders, "finish.glsl"));
            // How much of the sharpening the shader can do at most.
            amounts.Add("sharpen=" + Amount(sharpen, "0.4", "0.8"));
            // The deviation of the grain in code values.
            amounts.Add("grain=" + Amount(grain, "1", "2"));
        }
        Add("glsl-shaders", string.Join(';', shaders));
        Add("glsl-shader-opts", string.Join(',', amounts));

        // The renderer's own debanding smooths a step out when it is lower than the threshold: mpv's 48 is three
        // quarters of one 8-bit value, which leaves the steps of two to five values in heavily compressed dark
        // scenes as they are. Further passes cost as much again each and take next to nothing more, so there is one.
        Add("deband", deband != PlaybackSettings.DebandOff && hdr ? "yes" : "no");
        Add("deband-iterations", "1");
        Add("deband-threshold", strong ? "200" : "100");
        Add("deband-range", strong ? "32" : "20");
        Add("deband-grain", strong ? "48" : "32");
        Add("target-colorspace-hint", settings.HdrMode == PlaybackSettings.HdrToSdr ? "no" : "auto");
    }
}
