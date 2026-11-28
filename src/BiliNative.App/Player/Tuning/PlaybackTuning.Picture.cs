using System.Globalization;

namespace BiliNative.App.Player.Tuning;

internal static partial class PlaybackTuning
{
    /// <summary>Brightness, contrast and saturation are renderer properties (-100..100, 0 unchanged); they are always set so that a reset takes effect.</summary>
    static partial void AddPictureOptions(List<KeyValuePair<string, string>> options)
    {
        var settings = Settings;
        options.Add(new("brightness", settings.Brightness.ToString(CultureInfo.InvariantCulture)));
        options.Add(new("contrast", settings.Contrast.ToString(CultureInfo.InvariantCulture)));
        options.Add(new("saturation", settings.Saturation.ToString(CultureInfo.InvariantCulture)));
    }
}
