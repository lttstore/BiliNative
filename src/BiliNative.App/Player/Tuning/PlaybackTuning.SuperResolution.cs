using BiliNative.App.Services;

namespace BiliNative.App.Player.Tuning;

internal static partial class PlaybackTuning
{
    private static bool? _driverSuperResolution;

    /// <summary>Whether this computer has a graphics adapter that super resolution runs on.</summary>
    public static bool SupportsSuperResolution => GraphicsAdapters.Rtx is not null;

    /// <summary>
    /// Whether the driver of that adapter has RTX Video Super Resolution turned on, without which enlarging with it
    /// does nothing. Read on the UI thread; it is read again by <see cref="RefreshDriverSettings"/>.
    /// </summary>
    public static bool IsDriverSuperResolutionOn => _driverSuperResolution ??= GraphicsAdapters.IsVideoSuperResolutionOn();

    /// <summary>
    /// Whether the player has a super resolution button: the setting is on, the computer has the adapter and its
    /// driver enlarges with it. The button is unavailable while 省电 is in effect. Read on the UI thread.
    /// </summary>
    public static bool IsSuperResolutionOffered =>
        Settings.SuperResolution == PlaybackSettings.SuperResolutionRtx && SupportsSuperResolution && IsDriverSuperResolutionOn;

    /// <summary>
    /// The adapter a player with super resolution renders on; null while it is not offered (see
    /// <see cref="IsSuperResolutionOffered"/>) or 省电 is in effect. Read on the UI thread.
    /// </summary>
    public static string? SuperResolutionAdapter => IsSuperResolutionOffered && !IsSavingPower ? GraphicsAdapters.Rtx : null;

    /// <summary>
    /// Reads the driver's settings again and brings the open players and pages in line when they changed. Called on
    /// the UI thread when a window of the app is activated: the user turns the setting on or off in NVIDIA's app.
    /// </summary>
    public static void RefreshDriverSettings()
    {
        if (!SupportsSuperResolution)
        {
            return;
        }
        var on = GraphicsAdapters.IsVideoSuperResolutionOn();
        var known = _driverSuperResolution;
        _driverSuperResolution = on;
        if (known is not null && known != on)
        {
            NotifyChanged();
        }
    }
}
