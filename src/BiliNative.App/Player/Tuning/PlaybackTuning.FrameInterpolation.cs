using BiliNative.App.Services;
using Microsoft.UI.Dispatching;

namespace BiliNative.App.Player.Tuning;

internal static partial class PlaybackTuning
{
    private static Task? _opticalFlowSearch;
    private static volatile bool _opticalFlowSearched;
    private static volatile string? _opticalFlowAdapter;

    /// <summary>
    /// Starts looking for an adapter that frame interpolation runs on, the first time it is asked for: on a worker
    /// thread, and <see cref="Changed"/> is raised on this thread once it is known. Called on the UI thread.
    /// </summary>
    public static void FindFrameInterpolationAdapter()
    {
        if (_opticalFlowSearch is not null || DispatcherQueue.GetForCurrentThread() is not { } queue)
        {
            return;
        }
        _opticalFlowSearch = Task.Run(() =>
        {
            _opticalFlowAdapter = OpticalFlowAdapter.Find();
            _opticalFlowSearched = true;
            queue.TryEnqueue(NotifyChanged);
        });
    }

    /// <summary>Whether the look for an adapter that frame interpolation runs on has finished.</summary>
    public static bool IsFrameInterpolationAdapterKnown => _opticalFlowSearched;

    /// <summary>
    /// The adapter frame interpolation runs on, by the name mpv's <c>vulkan-device</c> selects it; null while it is
    /// being looked for and on a computer without one.
    /// </summary>
    public static string? FrameInterpolationAdapter => _opticalFlowAdapter;

    /// <summary>Whether the player has a 插帧 button: the setting is on and an adapter supports it. It is unavailable while 省电 is in effect.</summary>
    public static bool IsFrameInterpolationOffered => Settings.FrameInterpolation && FrameInterpolationAdapter is not null;

    /// <summary>The hardware decoding the decoding setting asks for, which the renderer of a player without frame interpolation uses.</summary>
    public static string DecoderHwdec
    {
        get
        {
            var options = new List<KeyValuePair<string, string>>();
            AddDecoderOptions(options);
            return options.LastOrDefault(o => o.Key == "hwdec").Value ?? "auto-safe";
        }
    }
}
