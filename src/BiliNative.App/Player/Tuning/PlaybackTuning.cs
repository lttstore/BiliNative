using BiliNative.App.Services;
using BiliNative.Player;

namespace BiliNative.App.Player.Tuning;

/// <summary>
/// Turns the playback settings into mpv options and keeps the players that are open in line with them. Each concern
/// (rendering, picture adjustment, cache, decoding) contributes its options in a part of its own; the same names
/// serve as options when a player is created and as properties when a setting changes while it plays.
/// </summary>
internal static partial class PlaybackTuning
{
    /// <summary>Raised on the UI thread when a setting that changes how open players render, decode or buffer changes.</summary>
    public static event Action? Changed;

    public static PlaybackSettings Settings => AppSettings.Current.Playback;

    /// <summary>
    /// Held while super resolution or frame interpolation replaces a player's renderer, so that the two never
    /// replace it at once: each replacement takes the renderer down and up again.
    /// </summary>
    public static readonly Lock RendererChange = new();

    /// <summary>Saves the settings and brings every open player in line with them.</summary>
    public static void SaveAndApply()
    {
        AppSettings.Current.Save();
        NotifyChanged();
    }

    /// <summary>Brings every open player in line with the settings, for changes that come from outside the settings file.</summary>
    public static void NotifyChanged() => Changed?.Invoke();

    /// <summary>
    /// The options a player showing the main picture is created with. <paramref name="includeCache"/> is false for
    /// players that size their cache themselves; <paramref name="hdr"/> says that the video it shows is HDR.
    /// </summary>
    public static List<KeyValuePair<string, string>> Options(bool includeCache = true, bool hdr = false)
    {
        var options = new List<KeyValuePair<string, string>>();
        AddRenderOptions(options, hdr);
        AddPictureOptions(options);
        AddDecoderOptions(options);
        if (includeCache)
        {
            AddCacheOptions(options);
        }
        return options;
    }

    /// <summary>
    /// The options of a second player that stands in for the main one while its stream changes: it must look the
    /// same, so rendering and picture follow the settings, while it keeps its own decoding and cache.
    /// </summary>
    public static List<KeyValuePair<string, string>> PictureOptions()
    {
        var options = new List<KeyValuePair<string, string>>();
        AddRenderOptions(options, hdr: false);
        AddPictureOptions(options);
        return options;
    }

    /// <summary>
    /// Keeps <paramref name="player"/>, created with <see cref="Options"/>, in line with the settings whenever they
    /// change and with the kind of video it shows, until the result is disposed.
    /// </summary>
    public static IDisposable Attach(MpvPlayer player, bool includeCache = true)
    {
        var attachment = new Attachment(player, includeCache);
        Changed += attachment.Apply;
        player.VideoReconfigured += attachment.OnVideoReconfigured;
        return attachment;
    }

    static partial void AddRenderOptions(List<KeyValuePair<string, string>> options, bool hdr);

    static partial void AddPictureOptions(List<KeyValuePair<string, string>> options);

    static partial void AddDecoderOptions(List<KeyValuePair<string, string>> options);

    static partial void AddCacheOptions(List<KeyValuePair<string, string>> options);

    private sealed class Attachment(MpvPlayer player, bool includeCache) : IDisposable
    {
        /// <summary>What the player has been given, so that only what changed is set again: setting a rendering option reconfigures the renderer even to the same value.</summary>
        private readonly Dictionary<string, string> _applied = new(Options(includeCache));
        /// <summary>Settings change on the UI thread, the video on mpv's event thread.</summary>
        private readonly Lock _gate = new();
        private bool _hdr;
        private bool _disposed;

        public void Apply()
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }
                foreach (var (name, value) in Options(includeCache, _hdr))
                {
                    if (_applied.TryGetValue(name, out var current) && current == value)
                    {
                        continue;
                    }
                    _applied[name] = value;
                    try
                    {
                        // Asynchronous: setting some of these waits for mpv's playback loop, which must not hold up the UI thread.
                        player.CommandAsync("set", name, value);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
                    {
                        AppLog.Write("tuning", $"set {name}={value} failed: {ex.Message}");
                    }
                }
            }
        }

        /// <summary>The video's format is known, or has changed: HDR video is rendered with other options.</summary>
        public void OnVideoReconfigured()
        {
            bool hdr;
            try
            {
                hdr = player.GetPropertyString("video-params/gamma") is "pq" or "hlg";
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                return;
            }
            lock (_gate)
            {
                if (hdr == _hdr)
                {
                    return;
                }
                _hdr = hdr;
            }
            Apply();
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _disposed = true;
            }
            Changed -= Apply;
            player.VideoReconfigured -= OnVideoReconfigured;
        }
    }
}
