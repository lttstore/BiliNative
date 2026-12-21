using BiliNative.Network.Playback;

namespace BiliNative.App.Services;

/// <summary>Playback preferences kept in settings.json. String choices are stored as the lowercase names below.</summary>
internal sealed class PlaybackSettings
{
    public const string ModePowerSaving = "power";
    public const string ModeBalanced = "balanced";
    public const string ModeHigh = "high";

    public const string HdrAuto = "auto";
    public const string HdrToSdr = "sdr";

    public const string DebandOff = "off";
    public const string DebandStandard = "standard";
    public const string DebandStrong = "strong";

    /// <summary>The amounts 锐化 and 颗粒 come in.</summary>
    public const string AmountOff = "off";
    public const string AmountLight = "light";
    public const string AmountStrong = "strong";

    public const string SuperResolutionOff = "off";
    public const string SuperResolutionRtx = "rtx";

    public const string DecoderAuto = "auto";
    public const string DecoderSoftware = "software";

    public const string CacheSmall = "small";
    public const string CacheStandard = "standard";
    public const string CacheLarge = "large";

    /// <summary>音量均衡 values, as shown in the player menu.</summary>
    public const int VolumeBalanceStandard = 0;
    public const int VolumeBalanceHighDynamic = 1;
    public const int VolumeBalanceOff = 2;

    /// <summary>Picture adjustments range from -<see cref="PictureRange"/> to +<see cref="PictureRange"/>; 0 leaves the picture as it is.</summary>
    public const int PictureRange = 100;

    /// <summary>What the automatic quality favours: 0 = frame rate first … 4 = resolution first.</summary>
    public int AutoQualityPreference { get; set; } = QualityLadder.DefaultPreference;

    /// <summary>
    /// 性能模式 while the computer runs on its charger. The mode sets how much work the renderer spends on scaling
    /// and conversion; 省电 also turns off debanding, sharpening, grain, super resolution and the automatic
    /// quality's 60 fps and 4K streams. Windows' energy saver runs everything in 省电 whatever is chosen.
    /// </summary>
    public string PerformanceMode { get; set; } = ModeBalanced;

    /// <summary>性能模式 while the computer runs on battery.</summary>
    public string BatteryPerformanceMode { get; set; } = ModePowerSaving;

    /// <summary>Earlier name of <see cref="PerformanceMode"/>, read once to carry an older settings file over.</summary>
    public string? RenderQuality { get; set; }

    /// <summary>
    /// Earlier switch that dropped to 省电 on battery, read once to carry an older settings file over: off, the
    /// battery keeps the mode chosen for the charger.
    /// </summary>
    public bool? PowerSaveOnBattery { get; set; }

    /// <summary>
    /// 去色带: how far the banding that low bit rates leave in gradients and dark scenes is smoothed out. 增强 also
    /// takes the coarser steps of heavily compressed dark scenes, and with them the faintest of the real texture there.
    /// </summary>
    public string DebandLevel { get; set; } = DebandStandard;

    /// <summary>Earlier switch for <see cref="DebandLevel"/>, read once to carry an older settings file over.</summary>
    public bool? Deband { get; set; }

    /// <summary>
    /// 锐化: how much the picture is sharpened at the size it is shown, one of the amounts. Leaves dark and flat
    /// areas alone, where there is only noise to bring out.
    /// </summary>
    public string Sharpen { get; set; } = AmountOff;

    /// <summary>
    /// 颗粒: how much fine grain, new in every frame, is laid over the picture, one of the amounts. It gives
    /// areas that compression has left too smooth a surface again and hides what banding is left.
    /// </summary>
    public string Grain { get; set; } = AmountOff;

    /// <summary>HDR 显示方式: HDR output when the display is in HDR mode, or always mapped to SDR.</summary>
    public string HdrMode { get; set; } = HdrAuto;

    /// <summary>
    /// 超分辨率: off, or NVIDIA RTX Video Super Resolution on offer in the player, which then has a button for it.
    /// Not on offer while rendering saves power.
    /// </summary>
    public string SuperResolution { get; set; } = SuperResolutionOff;

    /// <summary>The player's super resolution button is on: the quality menu lists the resolutions to enlarge to.</summary>
    public bool SuperResolutionMenu { get; set; }

    /// <summary>
    /// The resolution last chosen to enlarge to: a height, -1 for 自动（超分）, 0 for none. Kept while the button is
    /// off, so that turning it on again, now or for a later video, takes it up again.
    /// </summary>
    public int SuperResolutionChoice { get; set; }

    /// <summary>
    /// 仅在全屏时启用超分: the picture is enlarged no further than it is shown, so in a window smaller than the
    /// result it is not enlarged at all. Off, it is enlarged to the chosen resolution in any window and the
    /// renderer fits that to the window, which keeps resizing and leaving fullscreen from changing the filter.
    /// </summary>
    public bool SuperResolutionFullScreenOnly { get; set; } = true;

    /// <summary>
    /// 后台运行时保持超分运行: super resolution keeps the graphics adapter while the player is minimized or covered,
    /// so coming back to it does not hold the picture while the renderer moves; the adapter then never rests.
    /// </summary>
    public bool SuperResolutionInBackground { get; set; }

    /// <summary>
    /// 插帧: the player has a button that raises the frame rate of a video to <see cref="FrameRates"/> by making up
    /// the frames in between on an NVIDIA adapter's optical flow engine. Only on offer where an adapter supports it.
    /// </summary>
    public bool FrameInterpolation { get; set; }

    /// <summary>
    /// The frame rate last chosen with the player's 插帧 button, one of <see cref="FrameRates"/>, 0 for none.
    /// Carried from video to video.
    /// </summary>
    public int FrameInterpolationChoice { get; set; }

    /// <summary>The frame rates 插帧 raises a video to.</summary>
    public static readonly int[] FrameRates = [60, 120];

    /// <summary>解码方式: hardware decoding where possible, or software decoding only.</summary>
    public string Decoder { get; set; } = DecoderAuto;

    /// <summary>缓存大小: how much video is kept ahead of and behind the playback position.</summary>
    public string CacheSize { get; set; } = CacheStandard;

    /// <summary>音量均衡: <see cref="VolumeBalanceStandard"/>, <see cref="VolumeBalanceHighDynamic"/> or <see cref="VolumeBalanceOff"/>.</summary>
    public int VolumeBalance { get; set; } = VolumeBalanceStandard;

    public int Brightness { get; set; }

    public int Contrast { get; set; }

    public int Saturation { get; set; }

    internal void Normalize()
    {
        AutoQualityPreference = QualityLadder.ClampPreference(AutoQualityPreference);
        if (RenderQuality is not null)
        {
            PerformanceMode = RenderQuality;
            BatteryPerformanceMode = PowerSaveOnBattery == false ? RenderQuality : ModePowerSaving;
            RenderQuality = null;
        }
        PowerSaveOnBattery = null;
        if (Deband is { } deband)
        {
            DebandLevel = deband ? DebandStandard : DebandOff;
            Deband = null;
        }
        DebandLevel = DebandLevel is DebandOff or DebandStandard or DebandStrong ? DebandLevel : DebandStandard;
        Sharpen = IsAmount(Sharpen) ? Sharpen : AmountOff;
        Grain = IsAmount(Grain) ? Grain : AmountOff;
        PerformanceMode = IsMode(PerformanceMode) ? PerformanceMode : ModeBalanced;
        BatteryPerformanceMode = IsMode(BatteryPerformanceMode) ? BatteryPerformanceMode : ModePowerSaving;
        HdrMode = HdrMode is HdrAuto or HdrToSdr ? HdrMode : HdrAuto;
        SuperResolution = SuperResolution is SuperResolutionOff or SuperResolutionRtx ? SuperResolution : SuperResolutionOff;
        SuperResolutionChoice = SuperResolutionChoice is > 0 or -1 ? SuperResolutionChoice : 0;
        FrameInterpolationChoice = FrameRates.Contains(FrameInterpolationChoice) && !SuperResolutionMenu ? FrameInterpolationChoice : 0;
        Decoder = Decoder is DecoderAuto or DecoderSoftware ? Decoder : DecoderAuto;
        CacheSize = CacheSize is CacheSmall or CacheStandard or CacheLarge ? CacheSize : CacheStandard;
        VolumeBalance = VolumeBalance is VolumeBalanceStandard or VolumeBalanceHighDynamic or VolumeBalanceOff
            ? VolumeBalance
            : VolumeBalanceStandard;
        Brightness = Math.Clamp(Brightness, -PictureRange, PictureRange);
        Contrast = Math.Clamp(Contrast, -PictureRange, PictureRange);
        Saturation = Math.Clamp(Saturation, -PictureRange, PictureRange);
    }

    public static bool IsMode(string? value) => value is ModePowerSaving or ModeBalanced or ModeHigh;

    public static bool IsAmount(string? value) => value is AmountOff or AmountLight or AmountStrong;
}
