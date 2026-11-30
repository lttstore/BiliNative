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
    /// The adapter a player with super resolution renders on; null while the setting is off, the computer has no
    /// such adapter or its driver does not enlarge with it, or rendering saves power. Read on the UI thread.
    /// </summary>
    public static string? SuperResolutionAdapter =>
        Settings.SuperResolution == PlaybackSettings.SuperResolutionRtx && !IsSavingPower && IsDriverSuperResolutionOn
            ? GraphicsAdapters.Rtx
            : null;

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
