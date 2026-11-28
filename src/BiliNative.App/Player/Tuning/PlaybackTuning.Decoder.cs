using BiliNative.App.Services;

namespace BiliNative.App.Player.Tuning;

internal static partial class PlaybackTuning
{
    /// <summary>Hardware decoding with software fallback, or software decoding only.</summary>
    static partial void AddDecoderOptions(List<KeyValuePair<string, string>> options) =>
        options.Add(new("hwdec", Settings.Decoder == PlaybackSettings.DecoderSoftware ? "no" : "d3d11va,auto-safe"));
}
