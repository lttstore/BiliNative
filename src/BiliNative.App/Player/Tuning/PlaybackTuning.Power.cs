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
    private static volatile bool _energySaver;

    /// <summary>True while the computer runs on battery, as <see cref="BatterySettleTime"/> confirms it.</summary>
    public static bool IsOnBattery
    {
        get
        {
            EnsurePowerWatch();
            return _onBattery;
        }
    }

    /// <summary>True while Windows' energy saver (节能模式) is on.</summary>
    public static bool IsEnergySaverOn
    {
        get
        {
            EnsurePowerWatch();
            return _energySaver;
        }
    }

    /// <summary>The 性能模式 chosen for the power source the computer runs on.</summary>
    public static string ChosenPerformanceMode => IsOnBattery ? Settings.BatteryPerformanceMode : Settings.PerformanceMode;

    /// <summary>The 性能模式 in effect: the one chosen for the power source, or 省电 while Windows saves energy.</summary>
    public static string PerformanceMode => IsEnergySaverOn ? PlaybackSettings.ModePowerSaving : ChosenPerformanceMode;

    /// <summary>
    /// True while 省电 is in effect: rendering takes the cheapest path, debanding and super resolution are off and
    /// the automatic quality leaves out 60 fps and 4K.
    /// </summary>
    public static bool IsSavingPower => PerformanceMode == PlaybackSettings.ModePowerSaving;

    /// <summary>Chooses the 性能模式 of the power source the computer runs on, saves it and applies it.</summary>
    public static void SetPerformanceMode(string mode)
    {
        if (!PlaybackSettings.IsMode(mode))
        {
            return;
        }
        if (IsOnBattery)
        {
            Settings.BatteryPerformanceMode = mode;
        }
        else
        {
            Settings.PerformanceMode = mode;
        }
        SaveAndApply();
    }

    /// <summary>
    /// Starts following the power source and the energy saver the first time they are needed on a thread with a
    /// dispatcher queue. The change events arrive on a background thread and are forwarded to that queue before
    /// the players are updated; a change to battery is taken up after <see cref="BatterySettleTime"/>, a change
    /// back at once.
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
            _energySaver = PowerManager.EnergySaverStatus == EnergySaverStatus.On;

            void FollowSource()
            {
                var onBattery = PowerManager.PowerSourceKind == PowerSourceKind.DC;
                if (onBattery != _onBattery)
                {
                    _onBattery = onBattery;
                    NotifyChanged();
                }
            }

            var settle = queue.CreateTimer();
            settle.Interval = BatterySettleTime;
            settle.IsRepeating = false;
            settle.Tick += (_, _) => FollowSource();
            PowerManager.PowerSourceKindChanged += (_, _) => queue.TryEnqueue(() =>
            {
                settle.Stop();
                if (PowerManager.PowerSourceKind == PowerSourceKind.DC)
                {
                    settle.Start();
                }
                else
                {
                    FollowSource();
                }
            });
            PowerManager.EnergySaverStatusChanged += (_, _) => queue.TryEnqueue(() =>
            {
                var on = PowerManager.EnergySaverStatus == EnergySaverStatus.On;
                if (on != _energySaver)
                {
                    _energySaver = on;
                    NotifyChanged();
                }
            });
            _powerQueue = queue;
        }
    }
}
