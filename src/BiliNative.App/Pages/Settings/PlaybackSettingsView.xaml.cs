using BiliNative.App.Player.Tuning;
using BiliNative.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BiliNative.App.Pages.Settings;

/// <summary>The 播放与画质 tab of the settings page: performance mode, picture quality, HDR, decoding and cache.</summary>
public sealed partial class PlaybackSettingsView : UserControl
{
    private readonly PlaybackSettings _settings = PlaybackTuning.Settings;
    private bool _syncing;

    public PlaybackSettingsView()
    {
        InitializeComponent();

        foreach (var (panel, apply) in new (Panel, Action<string>)[]
        {
            (PerformanceOptions, v => _settings.PerformanceMode = v),
            (BatteryPerformanceOptions, v => _settings.BatteryPerformanceMode = v),
            (DebandOptions, v => _settings.DebandLevel = v),
            (SharpenOptions, v => _settings.Sharpen = v),
            (GrainOptions, v => _settings.Grain = v),
            (HdrOptions, v => _settings.HdrMode = v),
            (DecoderOptions, v => _settings.Decoder = v),
            (CacheOptions, v => _settings.CacheSize = v),
        })
        {
            foreach (var radio in panel.Children.OfType<RadioButton>())
            {
                radio.Checked += (s, _) =>
                {
                    if (!_syncing)
                    {
                        apply((string)((RadioButton)s).Tag);
                        SaveAndSync();
                    }
                };
            }
        }

        Sync();
        Loaded += (_, _) =>
        {
            PlaybackTuning.Changed += OnTuningChanged;
            PlaybackTuning.FindFrameInterpolationAdapter();
            Sync();
        };
        Unloaded += (_, _) => PlaybackTuning.Changed -= OnTuningChanged;
    }

    private void OnTuningChanged() => Sync();

    private void OnSuperResolutionToggleClick(object sender, RoutedEventArgs e)
    {
        _settings.SuperResolution = SuperResolutionToggle.IsChecked == true
            ? PlaybackSettings.SuperResolutionRtx
            : PlaybackSettings.SuperResolutionOff;
        SaveAndSync();
    }

    private void OnSuperResolutionFullScreenToggleClick(object sender, RoutedEventArgs e)
    {
        _settings.SuperResolutionFullScreenOnly = SuperResolutionFullScreenToggle.IsChecked == true;
        SaveAndSync();
    }

    private void OnSuperResolutionBackgroundToggleClick(object sender, RoutedEventArgs e)
    {
        _settings.SuperResolutionInBackground = SuperResolutionBackgroundToggle.IsChecked == true;
        SaveAndSync();
    }

    private void OnFrameInterpolationToggleClick(object sender, RoutedEventArgs e)
    {
        _settings.FrameInterpolation = FrameInterpolationToggle.IsChecked == true;
        SaveAndSync();
    }

    private void SaveAndSync()
    {
        PlaybackTuning.SaveAndApply();
        Sync();
    }

    private void Sync()
    {
        _syncing = true;
        try
        {
            Check(PerformanceOptions, _settings.PerformanceMode);
            Check(BatteryPerformanceOptions, _settings.BatteryPerformanceMode);
            Check(HdrOptions, _settings.HdrMode);
            Check(DecoderOptions, _settings.Decoder);
            Check(CacheOptions, _settings.CacheSize);
            Check(DebandOptions, _settings.DebandLevel);
            Check(SharpenOptions, _settings.Sharpen);
            Check(GrainOptions, _settings.Grain);
            var supported = PlaybackTuning.SupportsSuperResolution;
            var usable = supported && PlaybackTuning.IsDriverSuperResolutionOn;
            SuperResolutionToggle.IsEnabled = usable;
            SuperResolutionToggle.IsChecked = usable && _settings.SuperResolution == PlaybackSettings.SuperResolutionRtx;
            SuperResolutionFullScreenToggle.IsEnabled = SuperResolutionToggle.IsChecked == true;
            SuperResolutionFullScreenToggle.IsChecked = _settings.SuperResolutionFullScreenOnly;
            SuperResolutionBackgroundToggle.IsEnabled = SuperResolutionToggle.IsChecked == true;
            SuperResolutionBackgroundToggle.IsChecked = _settings.SuperResolutionInBackground;
            SuperResolutionNote.Text = !supported
                ? "需要 NVIDIA RTX 显卡，这台电脑上没有找到。"
                : !usable
                    ? "需要先在 NVIDIA App 的「系统 → 视频」里打开 RTX 视频增强的「超分辨率」（或在 NVIDIA 控制面板的「调整视频图像设置」里勾选），打开后回到这里即可开启。"
                    : "开启后播放器控制栏出现「超分」按钮，按下后可以在清晰度里选择超分到更高的分辨率，由 NVIDIA RTX 显卡放大并修复压缩痕迹。";
            var interpolationKnown = PlaybackTuning.IsFrameInterpolationAdapterKnown;
            var interpolationSupported = PlaybackTuning.FrameInterpolationAdapter is not null;
            FrameInterpolationToggle.IsEnabled = interpolationSupported;
            FrameInterpolationToggle.IsChecked = interpolationSupported && _settings.FrameInterpolation;
            FrameInterpolationNote.Text = !interpolationKnown
                ? "正在检查显卡是否支持插帧……"
                : !interpolationSupported
                    ? "需要支持光流加速的 NVIDIA 显卡，这台电脑上没有找到。"
                    : "开启后播放器控制栏出现「插帧」按钮，可以把视频补到 60 或 120 帧，由 NVIDIA 显卡的光流引擎生成中间的画面。不能与超分辨率同时使用，不支持 4K 和 HDR 视频，省电模式下不可用。";
            PerformanceStatusNote.Text = PlaybackTuning.IsEnergySaverOn
                ? "Windows 节能模式已开启，当前按省电运行。"
                : $"当前{(PlaybackTuning.IsOnBattery ? "使用电池" : "接通电源")}，按{ModeName(PlaybackTuning.PerformanceMode)}运行。";
        }
        finally
        {
            _syncing = false;
        }
    }

    private static string ModeName(string mode) => mode switch
    {
        PlaybackSettings.ModePowerSaving => "省电",
        PlaybackSettings.ModeHigh => "高画质",
        _ => "均衡",
    };

    private static void Check(Panel options, string value)
    {
        foreach (var radio in options.Children.OfType<RadioButton>())
        {
            radio.IsChecked = (string)radio.Tag == value;
        }
    }
}
