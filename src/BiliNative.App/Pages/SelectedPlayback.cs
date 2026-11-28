using BiliNative.App.Player;
using BiliNative.App.Player.Tuning;
using BiliNative.App.Services;
using BiliNative.Player;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace BiliNative.App.Pages;

/// <summary>
/// The player of the 精选 page, inside the main window: the playback engine of the player window (view model,
/// <see cref="PlaybackController"/> with play URL, node and quality selection, mpv) rendering into a
/// <see cref="VideoSurface"/> below the main window's XAML layer, the watch history report and the account
/// actions. Created once and kept for the window's lifetime; used from the UI thread.
/// </summary>
internal sealed class SelectedPlayback : IDisposable
{
    /// <summary>A second player next to the player window's: a smaller demuxer cache than the default.</summary>
    private static readonly KeyValuePair<string, string>[] MpvOptions =
    [
        new("demuxer-max-bytes", "64MiB"),
        new("demuxer-max-back-bytes", "16MiB"),
    ];

    private readonly VideoSurface _surface;
    private readonly MpvPlayer _mpv;
    private readonly IDisposable _tuning;
    private readonly PlaybackController _controller;
    private readonly WatchProgressReporter _progress;
    private bool _disposed;

    public SelectedPlayback(nint window, DispatcherQueue dispatcher, FrameworkElement anchor)
    {
        _surface = new VideoSurface(window);
        if (!PlayerNativeMethods.KeepContentAboveSiblings(window))
        {
            AppLog.Write("selected", "the XAML layer was not found among the child windows");
        }
        try
        {
            // The page sizes its cache itself: it plays one entry of a stream after another.
            _mpv = MpvPlayer.Create(_surface.Handle, [.. PlaybackTuning.Options(includeCache: false), .. MpvOptions]);
        }
        catch
        {
            _surface.Dispose();
            throw;
        }
        ViewModel = new PlayerViewModel(new StreamDetailSource(new LivePlayerDetailSource(App.Bili)))
        {
            // The page moves on to the next entry of the stream instead of the next part.
            AutoNext = false,
        };
        _tuning = PlaybackTuning.Attach(_mpv, includeCache: false);
        _controller = new PlaybackController(ViewModel, _mpv, App.Bili, App.Cdn, dispatcher, _surface);
        _progress = new WatchProgressReporter(ViewModel, dispatcher);
        Actions = new PlayerActions(ViewModel, anchor);
        _mpv.EofReachedChanged += eof =>
        {
            if (eof)
            {
                dispatcher.TryEnqueue(() =>
                {
                    if (!_disposed)
                    {
                        Ended?.Invoke();
                    }
                });
            }
        };
    }

    public PlayerViewModel ViewModel { get; }

    public PlayerActions Actions { get; }

    /// <summary>The current video played to its end.</summary>
    public event Action? Ended;

    /// <summary>Starts <paramref name="card"/> from the beginning, replacing what plays.</summary>
    public void Open(BiliNative.Network.Models.VideoCard card) =>
        ViewModel.Open(new PlayerLaunchRequest(card.Bvid, card.Cid, card.Title, card.CoverUrl));

    /// <summary>Pauses at once, also a video whose load is still under way.</summary>
    public void Pause()
    {
        ViewModel.IsPlaying = false;
        if (!_disposed)
        {
            _mpv.Pause();
        }
    }

    /// <summary>Places the video over <paramref name="bounds"/> (client pixels of the main window).</summary>
    public void Place(RectInt32 bounds)
    {
        _surface.EnsureBottom();
        _surface.SetBounds(bounds);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        ViewModel.IsPlaying = false;
        _progress.Report();
        _controller.Dispose();
        _tuning.Dispose();
        _mpv.Dispose();
        _surface.Dispose();
    }

    /// <summary>The details the page shows; the related list and the comments are not loaded.</summary>
    private sealed class StreamDetailSource(IPlayerDetailSource inner) : IPlayerDetailSource
    {
        public Task<VideoDetail> GetDetailAsync(PlayerLaunchRequest request, CancellationToken cancellationToken) =>
            inner.GetDetailAsync(request, cancellationToken);

        public Task<IReadOnlyList<RelatedVideo>> GetRelatedAsync(string bvid, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<RelatedVideo>>([]);

        public Task<BiliNative.Network.Models.PlayerInfo> GetPlayerInfoAsync(long aid, long cid, CancellationToken cancellationToken) =>
            Task.FromResult(new BiliNative.Network.Models.PlayerInfo());

        public Task<CommentPage> GetCommentsAsync(long aid, CommentSort sort, int page, CancellationToken cancellationToken) =>
            Task.FromResult(new CommentPage(0, [], false));

        public Task<ReplyPage> GetRepliesAsync(long aid, long rootId, int page, CancellationToken cancellationToken) =>
            Task.FromResult(new ReplyPage(0, [], false));

        public Task<DialogPage> GetDialogAsync(long aid, long rootId, long dialogId, long? minFloor, CancellationToken cancellationToken) =>
            Task.FromResult(new DialogPage([], null));
    }
}
