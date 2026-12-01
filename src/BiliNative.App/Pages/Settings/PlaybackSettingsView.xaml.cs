using BiliNative.App.Player.Tuning;
using BiliNative.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BiliNative.App.Pages.Settings;

/// <summary>The 播放与画质 tab of the settings page: rendering quality, HDR, decoding and cache.</summary>
public sealed partial class PlaybackSettingsView : UserControl
{
    private readonly PlaybackSettings _settings = PlaybackTuning.Settings;
    private bool _syncing;

    public PlaybackSettingsView()
    {
        InitializeComponent();

        foreach (var (panel, apply) in new (Panel, Action<string>)[]
        {
            (QualityOptions, v => _settings.RenderQuality = v),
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
            Sync();
        };
        Unloaded += (_, _) => PlaybackTuning.Changed -= OnTuningChanged;
    }

    private void OnTuningChanged() => Sync();

    private void OnDebandToggleClick(object sender, RoutedEventArgs e)
    {
        _settings.Deband = DebandToggle.IsChecked == true;
        SaveAndSync();
    }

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

    private void OnPowerSaveToggleClick(object sender, RoutedEventArgs e)
    {
        _settings.PowerSaveOnBattery = PowerSaveToggle.IsChecked == true;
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
            Check(QualityOptions, _settings.RenderQuality);
            Check(HdrOptions, _settings.HdrMode);
            Check(DecoderOptions, _settings.Decoder);
            Check(CacheOptions, _settings.CacheSize);
            DebandToggle.IsChecked = _settings.Deband;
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
            PowerSaveToggle.IsChecked = _settings.PowerSaveOnBattery;
            QualityNote.Text = _settings.RenderQuality switch
            {
                PlaybackSettings.QualityPowerSaving => "最省电，画面略软。",
                PlaybackSettings.QualityHigh => "更精细的缩放，显卡负担明显更重。",
                _ => "默认，画质和功耗兼顾。",
            };
            PowerSavingNote.Visibility = PlaybackTuning.IsSavingPower ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _syncing = false;
        }
    }

    private static void Check(Panel options, string value)
    {
        foreach (var radio in options.Children.OfType<RadioButton>())
        {
            radio.IsChecked = (string)radio.Tag == value;
        }
    }
}
