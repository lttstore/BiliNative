using BiliNative.App.Services;

namespace BiliNative.App.Player.Tuning;

internal static partial class PlaybackTuning
{
    /// <summary>Whether this computer has a graphics adapter that super resolution runs on.</summary>
    public static bool SupportsSuperResolution => GraphicsAdapters.Rtx is not null;

    /// <summary>
    /// The adapter a player with super resolution renders on; null while the setting is off, the computer has no
    /// such adapter, or rendering saves power. Read on the UI thread.
    /// </summary>
    public static string? SuperResolutionAdapter =>
        Settings.SuperResolution == PlaybackSettings.SuperResolutionRtx && !IsSavingPower ? GraphicsAdapters.Rtx : null;
}
