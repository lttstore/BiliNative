using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using BiliNative.App.Models;
using BiliNative.App.Services;
using BiliNative.Network;
using BiliNative.Network.Models;
using BiliNative.Player;
using Qn = BiliNative.Network.Models.VideoQuality;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
using WinRT;

namespace BiliNative.App.Controls;

/// <summary>
/// The one inline preview shared by every <see cref="VideoCard"/> (`v-inline-player`): a muted, looping, video-only
/// 480P stream rendered off screen by a lazily created <see cref="MpvFrameSource"/> and copied frame by frame into a
/// single <see cref="WriteableBitmap"/> that the owning card displays.
/// </summary>
/// <remarks>
/// Only one card is hovered and only one preview runs at a time: hovering another card ends the previous card's hover,
/// which stops its preview. Deactivating or hiding the main window ends the hover as well. UI thread only, except
/// <see cref="OnFrameReady"/>.
/// <para>
/// The frame source is released (its mpv instance, threads, frame buffers and the shared bitmap) once no preview has
/// run for <see cref="IdleReleaseDelay"/>, or as soon as the main window is hidden, and is created again by the next
/// preview. A source is disposed on a background thread, and a replacement is only created after that disposal has
/// finished, so at most one mpv instance is ever alive.
/// </para>
/// </remarks>
internal static class VideoCardPreview
{
    private const string Referer = "https://www.bilibili.com/";

    /// <summary>How long the frame source is kept after the last preview stopped.</summary>
    private static readonly TimeSpan IdleReleaseDelay = TimeSpan.FromSeconds(30);

    private static readonly Guid IBufferByteAccessIid = new("905a0fef-bc53-11df-8c49-001e4fc686da");
    private static readonly FrameReader CopyFrameReader = CopyFrame;

    private static DispatcherQueue? _dispatcher;
    private static Task<MpvFrameSource?>? _sourceTask;
    private static MpvFrameSource? _source;
    private static Task _releaseTask = Task.CompletedTask;
    private static DispatcherQueueTimer? _idleTimer;
    private static bool _windowHooked;

    private static VideoCard? _hovered;
    private static VideoCard? _owner;
    private static CancellationTokenSource? _loadCts;
    private static long _generation;
    private static int _presentQueued;

    private static WriteableBitmap? _bitmap;
    private static nint _bitmapPixels;

    /// <summary>Marks <paramref name="card"/> as the hovered card, ending the hover of any other card.</summary>
    public static void EnterHover(VideoCard card)
    {
        HookWindow();
        if (_hovered is { } previous && !ReferenceEquals(previous, card))
        {
            previous.EndHover();
        }
        _hovered = card;
    }

    /// <summary>Clears the hover of <paramref name="card"/> and stops its preview.</summary>
    public static void LeaveHover(VideoCard card)
    {
        if (ReferenceEquals(_hovered, card))
        {
            _hovered = null;
        }
        if (ReferenceEquals(_owner, card))
        {
            StopCurrent();
        }
    }

    /// <summary>Starts the preview of <paramref name="item"/> on <paramref name="card"/>, rendered at the given pixel size.</summary>
    public static void Start(VideoCard card, VideoCardItem item, int pixelWidth, int pixelHeight)
    {
        if (!ReferenceEquals(_hovered, card) || !IsMainWindowForeground())
        {
            return;
        }
        StopCurrent();
        _dispatcher ??= DispatcherQueue.GetForCurrentThread();
        _owner = card;
        _idleTimer?.Stop();
        var cts = _loadCts = new CancellationTokenSource();
        _ = LoadAsync(item, pixelWidth, pixelHeight, cts);
    }

    private static async Task LoadAsync(VideoCardItem item, int pixelWidth, int pixelHeight, CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            var sourceTask = _sourceTask ??= CreateSourceAfter(_releaseTask);
            var playUrl = await App.Bili.Player.GetPlayUrlAsync(
                new PlayUrlRequest
                {
                    Bvid = item.Bvid,
                    Cid = item.Cid,
                    Quality = Qn.P480,
                    TryLook = !App.Bili.Session.IsAuthenticated,
                },
                token);
            if (token.IsCancellationRequested)
            {
                return;
            }
            var url = await ResolveVideoUrlAsync(playUrl, token);
            var source = await sourceTask;
            if (url is null || source is null || token.IsCancellationRequested || !ReferenceEquals(_sourceTask, sourceTask))
            {
                return;
            }
            _source = source;
            source.SetTargetSize(pixelWidth, pixelHeight);
            _generation = source.Load(url);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is BiliApiException or HttpRequestException or InvalidOperationException)
        {
            AppLog.Write("preview", $"{item.Bvid}/{item.Cid} failed: {ex.Message}");
        }
    }

    /// <summary>The 480P stream (else the lowest available), AVC first, on the preferred CDN node.</summary>
    private static async Task<string?> ResolveVideoUrlAsync(PlayUrlInfo playUrl, CancellationToken token)
    {
        if (playUrl.Videos.Count == 0)
        {
            return playUrl.ProgressiveSegments.OrderBy(s => s.Order).FirstOrDefault()?.Url;
        }
        var quality = playUrl.Videos.Any(v => v.Id == Qn.P480)
            ? Qn.P480
            : playUrl.Videos.Min(v => v.Id);
        var candidates = playUrl.Videos.Where(v => v.Id == quality).ToList();
        var video = candidates.FirstOrDefault(v => v.CodecId == VideoCodec.Avc)
            ?? candidates.FirstOrDefault(v => v.CodecId == VideoCodec.Hevc)
            ?? candidates[0];
        try
        {
            using var route = await App.Cdn.PrepareAsync(video, null, playUrl, token);
            return route.Current.VideoUrl;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Node selection is an optimisation: any failure plays the issued URL unchanged.
            AppLog.Write("preview", $"cdn prepare failed, using issued URL: {ex.Message}");
            return video.BaseUrl;
        }
    }

    /// <summary>Creates the source on a background thread once <paramref name="previousRelease"/> has finished.</summary>
    private static Task<MpvFrameSource?> CreateSourceAfter(Task previousRelease)
        => Task.Run(async () =>
        {
            await previousRelease.ConfigureAwait(false);
            return CreateSource();
        });

    private static MpvFrameSource? CreateSource()
    {
        try
        {
            var source = MpvFrameSource.Create(App.Bili.Options.UserAgent, Referer);
            source.FrameReady += OnFrameReady;
            return source;
        }
        catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        {
            AppLog.Write("preview", $"frame source unavailable: {ex.Message}");
            return null;
        }
    }

    private static void StopCurrent()
    {
        if (_owner is not { } owner)
        {
            return;
        }
        _owner = null;
        _loadCts?.Cancel();
        _loadCts = null;
        if (_generation != 0)
        {
            _generation = 0;
            _source?.Stop();
        }
        owner.HidePreview();
        ArmIdleTimer();
    }

    private static void ArmIdleTimer()
    {
        if (_sourceTask is null || _dispatcher is null)
        {
            return;
        }
        if (_idleTimer is null)
        {
            _idleTimer = _dispatcher.CreateTimer();
            _idleTimer.IsRepeating = false;
            _idleTimer.Tick += (_, _) =>
            {
                if (_owner is null)
                {
                    ReleaseSource();
                }
            };
        }
        _idleTimer.Interval = IdleReleaseDelay;
        _idleTimer.Start();
    }

    /// <summary>
    /// Stops any preview and discards the frame source, the shared bitmap and their pending creation. The source is
    /// disposed in the background; the next preview creates a new one after that disposal completes.
    /// </summary>
    private static void ReleaseSource()
    {
        StopCurrent();
        _idleTimer?.Stop();
        var sourceTask = _sourceTask;
        if (sourceTask is null)
        {
            return;
        }
        _sourceTask = null;
        _source = null;
        _generation = 0;
        _bitmap = null;
        _bitmapPixels = 0;
        var previousRelease = _releaseTask;
        _releaseTask = Task.Run(async () =>
        {
            await previousRelease.ConfigureAwait(false);
            var source = await sourceTask.ConfigureAwait(false);
            if (source is null)
            {
                return;
            }
            source.FrameReady -= OnFrameReady;
            try
            {
                source.Dispose();
            }
            catch (Exception ex)
            {
                AppLog.Write("preview", $"frame source release failed: {ex.Message}");
            }
        });
    }

    // Render thread: coalesce frames so at most one copy is queued on the UI thread.
    private static void OnFrameReady(long generation)
    {
        if (Interlocked.Exchange(ref _presentQueued, 1) == 0
            && _dispatcher?.TryEnqueue(DispatcherQueuePriority.High, Present) != true)
        {
            Interlocked.Exchange(ref _presentQueued, 0);
        }
    }

    private static void Present()
    {
        Interlocked.Exchange(ref _presentQueued, 0);
        if (_owner is not { } owner || _generation == 0 || _source is null)
        {
            return;
        }
        if (_source.TryReadFrame(_generation, CopyFrameReader) && _bitmap is not null)
        {
            _bitmap.Invalidate();
            owner.ShowPreview(_bitmap);
        }
    }

    private static unsafe void CopyFrame(ReadOnlySpan<byte> pixels, int width, int height, int stride)
    {
        if (_bitmap is null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height)
        {
            _bitmap = new WriteableBitmap(width, height);
            _bitmapPixels = GetBufferPointer(_bitmap.PixelBuffer);
        }
        var rowBytes = width * 4;
        if (_bitmapPixels == 0)
        {
            using var stream = _bitmap.PixelBuffer.AsStream();
            for (var y = 0; y < height; y++)
            {
                stream.Write(pixels.Slice(y * stride, rowBytes));
            }
            return;
        }
        var destination = new Span<byte>((void*)_bitmapPixels, rowBytes * height);
        if (stride == rowBytes)
        {
            pixels[..destination.Length].CopyTo(destination);
            return;
        }
        for (var y = 0; y < height; y++)
        {
            pixels.Slice(y * stride, rowBytes).CopyTo(destination.Slice(y * rowBytes, rowBytes));
        }
    }

    /// <summary>Address of a native buffer's bytes through <c>IBufferByteAccess</c>; 0 when unavailable.</summary>
    /// <remarks>A <see cref="WriteableBitmap"/>'s pixel memory stays at this address for the bitmap's lifetime.</remarks>
    private static unsafe nint GetBufferPointer(IBuffer buffer)
    {
        var unknown = MarshalInterface<IBuffer>.FromManaged(buffer);
        try
        {
            var iid = IBufferByteAccessIid;
            if (Marshal.QueryInterface(unknown, in iid, out var access) < 0)
            {
                return 0;
            }
            try
            {
                byte* data;
                var getBuffer = (delegate* unmanaged[Stdcall]<nint, byte**, int>)(*(void***)access)[3];
                return getBuffer(access, &data) < 0 ? 0 : (nint)data;
            }
            finally
            {
                Marshal.Release(access);
            }
        }
        finally
        {
            MarshalInterface<IBuffer>.DisposeAbi(unknown);
        }
    }

    private static void HookWindow()
    {
        if (_windowHooked || App.MainWindow is not { } window)
        {
            return;
        }
        _windowHooked = true;
        window.Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated)
            {
                _hovered?.EndHover();
            }
        };
        window.VisibilityChanged += (_, e) =>
        {
            if (!e.Visible)
            {
                _hovered?.EndHover();
                ReleaseSource();
            }
        };
    }

    private static bool IsMainWindowForeground()
        => App.MainWindow is { } window
            && NativeMethods.GetForegroundWindow() == WinRT.Interop.WindowNative.GetWindowHandle(window);
}
