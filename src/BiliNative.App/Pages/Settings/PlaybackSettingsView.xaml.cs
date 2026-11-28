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
