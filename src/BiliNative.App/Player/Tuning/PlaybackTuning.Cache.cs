using BiliNative.App.Services;

namespace BiliNative.App.Player.Tuning;

internal static partial class PlaybackTuning
{
    /// <summary>How much is buffered ahead of the playback position, how much is kept behind it, and for how many seconds.</summary>
    static partial void AddCacheOptions(List<KeyValuePair<string, string>> options)
    {
        var (ahead, behind, seconds) = Settings.CacheSize switch
        {
            PlaybackSettings.CacheSmall => ("64MiB", "16MiB", "30"),
            PlaybackSettings.CacheLarge => ("256MiB", "128MiB", "60"),
            _ => ("128MiB", "32MiB", "60"),
        };
        options.Add(new("demuxer-max-bytes", ahead));
        options.Add(new("demuxer-max-back-bytes", behind));
        options.Add(new("demuxer-readahead-secs", seconds));
    }
}
