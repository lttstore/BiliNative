using BiliNative.App.Services;
using Microsoft.UI.Dispatching;
using Microsoft.Windows.System.Power;

namespace BiliNative.App.Player.Tuning;

internal static partial class PlaybackTuning
{
    /// <summary>
    /// The computer counts as running on battery once it has done so this long. Under a heavy load some laptops
    /// report a second on battery with the charger plugged in, and what follows the power source is not all cheap
    /// to switch.
    /// </summary>
    private static readonly TimeSpan BatterySettleTime = TimeSpan.FromSeconds(5);

    private static readonly object PowerGate = new();
    private static DispatcherQueue? _powerQueue;
    private static volatile bool _onBattery;

    /// <summary>
    /// True while the computer runs on battery and the settings ask to save power there, so that rendering uses the
    /// power saving tier with debanding and super resolution off whatever is chosen.
    /// </summary>
    public static bool IsSavingPower
    {
        get
        {
            if (!Settings.PowerSaveOnBattery)
            {
                return false;
            }
            EnsurePowerWatch();
            return _onBattery;
        }
    }

    /// <summary>
    /// Option values per tier. The power saving tier follows mpv's <c>fast</c> profile and the high tier its
    /// <c>high-quality</c> profile; the balanced tier spells out mpv's defaults so that switching back restores them.
    /// </summary>
    static partial void AddRenderOptions(List<KeyValuePair<string, string>> options)
    {
        var settings = Settings;
        var saving = IsSavingPower;
        var tier = saving ? PlaybackSettings.QualityPowerSaving : settings.RenderQuality;

        void Add(string name, string value) => options.Add(new(name, value));

        switch (tier)
        {
            case PlaybackSettings.QualityPowerSaving:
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
            case PlaybackSettings.QualityHigh:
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
        Add("deband", settings.Deband && !saving ? "yes" : "no");
        Add("target-colorspace-hint", settings.HdrMode == PlaybackSettings.HdrToSdr ? "no" : "auto");
    }

    /// <summary>
    /// Starts following the power source the first time it is needed on a thread with a dispatcher queue. The change
    /// event arrives on a background thread and is forwarded to that queue before the players are updated; a change
    /// to battery is taken up after <see cref="BatterySettleTime"/>, a change back at once.
    /// </summary>
    private static void EnsurePowerWatch()
    {
        if (_powerQueue is not null)
        {
            return;
        }
        lock (PowerGate)
        {
            if (_powerQueue is not null || DispatcherQueue.GetForCurrentThread() is not { } queue)
            {
                return;
            }
            _onBattery = PowerManager.PowerSourceKind == PowerSourceKind.DC;

            void Follow()
            {
                var onBattery = PowerManager.PowerSourceKind == PowerSourceKind.DC;
                if (onBattery != _onBattery)
                {
                    _onBattery = onBattery;
                    if (Settings.PowerSaveOnBattery)
                    {
                        NotifyChanged();
                    }
                }
            }

            var settle = queue.CreateTimer();
            settle.Interval = BatterySettleTime;
            settle.IsRepeating = false;
            settle.Tick += (_, _) => Follow();
            PowerManager.PowerSourceKindChanged += (_, _) => queue.TryEnqueue(() =>
            {
                settle.Stop();
                if (PowerManager.PowerSourceKind == PowerSourceKind.DC)
                {
                    settle.Start();
                }
                else
                {
                    Follow();
                }
            });
            _powerQueue = queue;
        }
    }
}
