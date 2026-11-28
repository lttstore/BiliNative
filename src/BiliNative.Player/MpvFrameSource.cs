using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BiliNative.Player.Interop;

namespace BiliNative.Player;

/// <summary>Receives a rendered frame: 32-bit BGRA rows (alpha always 255), <paramref name="stride"/> bytes apart.</summary>
public delegate void FrameReader(ReadOnlySpan<byte> pixels, int width, int height, int stride);

/// <summary>
/// Off-screen libmpv instance for small muted video previews, drawn with the libmpv software render API into memory.
/// </summary>
/// <remarks>
/// Threads: mpv events are read on an event thread, and frames are rendered on a dedicated render thread whenever
/// mpv reports a new one, at the pixel size given by <see cref="SetTargetSize"/>. Each finished frame is published
/// to a front buffer and announced through <see cref="FrameReady"/> (raised on the render thread); consumers copy it
/// with <see cref="TryReadFrame"/> from any thread. Every <see cref="Load"/> starts a new generation, and frames are
/// published only once that generation's file has started playing, so a frame of an earlier file is never shown
/// for a later one. While stopped nothing is decoded or rendered.
/// </remarks>
public sealed unsafe class MpvFrameSource : IDisposable
{
    private const string TitlePrefix = "preview:";

    /// <summary>Row alignment the software renderer is fastest with.</summary>
    private const int StrideAlignment = 64;

    private static readonly byte[] ApiTypeSw = "sw\0"u8.ToArray();
    private static readonly byte[] FormatBgr0 = "bgr0\0"u8.ToArray();

    private readonly nint _ctx;
    private readonly Thread _eventThread;
    private readonly Thread _renderThread;
    private readonly AutoResetEvent _renderWake = new(false);
    private readonly ManualResetEventSlim _renderStarted = new(false);
    private readonly Lock _frameLock = new();
    private GCHandle _self;
    private nint _render;
    private string? _renderError;

    private FrameBuffer _back = new();
    private FrameBuffer _front = new();

    private long _targetSize;
    private long _generation;
    private long _playingGeneration;
    private volatile bool _disposing;
    private int _disposed;

    private MpvFrameSource(nint ctx)
    {
        _ctx = ctx;
        _self = GCHandle.Alloc(this);
        _eventThread = new Thread(EventLoop) { IsBackground = true, Name = "mpv-preview-events" };
        _renderThread = new Thread(RenderLoop) { IsBackground = true, Name = "mpv-preview-render" };
    }

    /// <summary>A frame of the given generation is ready to read. Raised on the render thread.</summary>
    public event Action<long>? FrameReady;

    /// <summary>Creates the mpv instance and its render thread; blocks until the render context exists.</summary>
    /// <param name="userAgent">HTTP User-Agent for stream requests.</param>
    /// <param name="referer">HTTP Referer for stream requests.</param>
    public static MpvFrameSource Create(string userAgent, string referer)
    {
        var ctx = MpvNative.Create();
        if (ctx == 0)
        {
            throw new InvalidOperationException("mpv_create failed.");
        }

        var source = new MpvFrameSource(ctx);
        try
        {
            foreach (var (name, value) in DefaultOptions(userAgent, referer))
            {
                Check(MpvNative.SetOptionString(ctx, name, value), $"option {name}={value}");
            }
            Check(MpvNative.Initialize(ctx), "mpv_initialize");

            // The render context must exist before the first file opens, or the libmpv VO fails to initialize.
            source._renderThread.Start();
            source._renderStarted.Wait();
            if (source._renderError is { } error)
            {
                throw new InvalidOperationException(error);
            }
            source._eventThread.Start();
            return source;
        }
        catch
        {
            source._disposing = true;
            source._renderWake.Set();
            if (source._renderThread.IsAlive)
            {
                source._renderThread.Join();
            }
            MpvNative.TerminateDestroy(ctx);
            source._self.Free();
            throw;
        }
    }

    private static IEnumerable<KeyValuePair<string, string>> DefaultOptions(string userAgent, string referer)
    {
        static KeyValuePair<string, string> O(string k, string v) => new(k, v);

        yield return O("vo", "libmpv");
        yield return O("config", "no");
        yield return O("terminal", "no");
        yield return O("load-scripts", "no");
        yield return O("ytdl", "no");
        yield return O("osc", "no");
        yield return O("osd-level", "0");
        yield return O("input-default-bindings", "no");
        yield return O("input-vo-keyboard", "no");
        yield return O("idle", "yes");
        yield return O("keep-open", "yes");
        yield return O("loop-file", "inf");

        // Video only: no audio track is selected or fetched, and no subtitles are looked up.
        yield return O("aid", "no");
        yield return O("mute", "yes");
        yield return O("sid", "no");
        yield return O("audio-file-auto", "no");
        yield return O("sub-auto", "no");

        // Decode on the GPU where possible and copy frames back for the software renderer.
        yield return O("hwdec", "auto-copy");
        yield return O("sws-fast", "yes");

        // A preview only needs a few seconds ahead.
        yield return O("cache", "yes");
        yield return O("demuxer-max-bytes", "16MiB");
        yield return O("demuxer-max-back-bytes", "4MiB");
        yield return O("network-timeout", "10");
        yield return O("stream-lavf-o", "reconnect=1,reconnect_streamed=1,reconnect_on_network_error=1,reconnect_delay_max=4");

        yield return O("user-agent", userAgent);
        yield return O("referrer", referer);
    }

    /// <summary>Sets the pixel size frames are rendered at; takes effect from the next frame.</summary>
    public void SetTargetSize(int width, int height)
    {
        Interlocked.Exchange(ref _targetSize, ((long)Math.Max(0, width) << 32) | (uint)Math.Max(0, height));
    }

    /// <summary>Opens <paramref name="url"/> from the start, replacing whatever is playing.</summary>
    /// <returns>The generation that frames of this file carry.</returns>
    public long Load(string url)
    {
        ThrowIfDisposed();
        var generation = Interlocked.Increment(ref _generation);
        Volatile.Write(ref _playingGeneration, 0);
        var options = $"force-media-title={TitlePrefix}{generation.ToString(CultureInfo.InvariantCulture)},start=0,pause=no";
        Check(MpvNative.Command(_ctx, ["loadfile", url, "replace", "-1", options], async: true), "loadfile");
        return generation;
    }

    /// <summary>Stops playback and drops the current generation; the instance stays idle until the next load.</summary>
    public void Stop()
    {
        ThrowIfDisposed();
        Interlocked.Increment(ref _generation);
        Volatile.Write(ref _playingGeneration, 0);
        Check(MpvNative.Command(_ctx, ["stop"], async: true), "stop");
    }

    /// <summary>
    /// Passes the latest published frame to <paramref name="reader"/> when it belongs to <paramref name="generation"/>.
    /// The pixels are only valid during the call.
    /// </summary>
    public bool TryReadFrame(long generation, FrameReader reader)
    {
        lock (_frameLock)
        {
            var frame = _front;
            if (frame.Generation != generation || frame.Pixels == null)
            {
                return false;
            }
            reader(new ReadOnlySpan<byte>(frame.Pixels, frame.Stride * frame.Height), frame.Width, frame.Height, frame.Stride);
            return true;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        Interlocked.Increment(ref _generation);
        Volatile.Write(ref _playingGeneration, 0);

        // The render context has to be freed before the mpv handle is destroyed.
        _disposing = true;
        _renderWake.Set();
        _renderThread.Join(TimeSpan.FromSeconds(3));

        MpvNative.Command(_ctx, ["quit"]);
        _eventThread.Join(TimeSpan.FromSeconds(3));
        MpvNative.TerminateDestroy(_ctx);

        lock (_frameLock)
        {
            _back.Free();
            _front.Free();
        }
        _self.Free();
        _renderWake.Dispose();
        _renderStarted.Dispose();
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    private static void Check(int error, string what)
    {
        if (error < 0)
        {
            throw new InvalidOperationException($"mpv {what}: {MpvNative.DescribeError(error)}");
        }
    }

    // Called by mpv on one of its own threads; rendering from here is not allowed, so it only wakes the render thread.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnRenderUpdate(nint state)
    {
        if (GCHandle.FromIntPtr(state).Target is MpvFrameSource source)
        {
            source._renderWake.Set();
        }
    }

    private void RenderLoop()
    {
        fixed (byte* apiType = ApiTypeSw)
        {
            var createParams = stackalloc MpvRenderParam[2];
            createParams[0] = new MpvRenderParam { Type = MpvRenderParamType.ApiType, Data = apiType };
            createParams[1] = default;
            nint render;
            var error = MpvNative.RenderContextCreate(&render, _ctx, createParams);
            if (error < 0)
            {
                _renderError = "mpv_render_context_create: " + MpvNative.DescribeError(error);
                _renderStarted.Set();
                return;
            }
            _render = render;
        }
        MpvNative.RenderContextSetUpdateCallback(_render, &OnRenderUpdate, GCHandle.ToIntPtr(_self));
        _renderStarted.Set();

        while (true)
        {
            _renderWake.WaitOne();
            if (_disposing)
            {
                break;
            }
            var flags = (MpvRenderUpdateFlags)MpvNative.RenderContextUpdate(_render);
            if ((flags & MpvRenderUpdateFlags.Frame) != 0)
            {
                RenderFrame();
            }
        }

        MpvNative.RenderContextSetUpdateCallback(_render, null, 0);
        MpvNative.RenderContextFree(_render);
        _render = 0;
    }

    /// <summary>
    /// Renders the pending frame. A frame mpv offers is always rendered, even when nobody will see it, because the
    /// VO waits for the render before it advances.
    /// </summary>
    private void RenderFrame()
    {
        var generation = Volatile.Read(ref _playingGeneration);
        var size = Interlocked.Read(ref _targetSize);
        var width = Math.Max(2, (int)(size >> 32));
        var height = Math.Max(2, (int)(uint)size);

        var buffer = _back;
        buffer.EnsureSize(width, height);

        var swSize = stackalloc int[2] { width, height };
        var stride = (nuint)buffer.Stride;
        fixed (byte* format = FormatBgr0)
        {
            var renderParams = stackalloc MpvRenderParam[5];
            renderParams[0] = new MpvRenderParam { Type = MpvRenderParamType.SwSize, Data = swSize };
            renderParams[1] = new MpvRenderParam { Type = MpvRenderParamType.SwFormat, Data = format };
            renderParams[2] = new MpvRenderParam { Type = MpvRenderParamType.SwStride, Data = &stride };
            renderParams[3] = new MpvRenderParam { Type = MpvRenderParamType.SwPointer, Data = buffer.Pixels };
            renderParams[4] = default;
            if (MpvNative.RenderContextRender(_render, renderParams) < 0)
            {
                return;
            }
        }

        if (generation == 0 || generation != Interlocked.Read(ref _generation))
        {
            return;
        }

        ForceOpaque(buffer.Pixels, buffer.Stride * buffer.Height);
        buffer.Generation = generation;
        lock (_frameLock)
        {
            (_front, _back) = (buffer, _front);
        }
        FrameReady?.Invoke(generation);
    }

    // "bgr0" leaves the fourth byte undefined; consumers expect opaque BGRA.
    private static void ForceOpaque(byte* pixels, int length)
    {
        var words = (uint*)pixels;
        var count = length / sizeof(uint);
        var i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            var alpha = new Vector<uint>(0xFF000000);
            for (; i <= count - Vector<uint>.Count; i += Vector<uint>.Count)
            {
                (Vector.Load(words + i) | alpha).Store(words + i);
            }
        }
        for (; i < count; i++)
        {
            words[i] |= 0xFF000000;
        }
    }

    private void EventLoop()
    {
        while (true)
        {
            var ev = MpvNative.WaitEvent(_ctx, -1);
            switch (ev->EventId)
            {
                case MpvEventId.Shutdown:
                    return;
                case MpvEventId.PlaybackRestart:
                    OnPlaybackRestart();
                    break;
            }
        }
    }

    /// <summary>Frames flow for the file whose title carries the current generation from here on.</summary>
    private void OnPlaybackRestart()
    {
        nint result = 0;
        if (MpvNative.GetProperty(_ctx, "media-title", MpvFormat.String, &result) < 0 || result == 0)
        {
            return;
        }
        string? title;
        try
        {
            title = Marshal.PtrToStringUTF8(result);
        }
        finally
        {
            MpvNative.Free(result);
        }
        if (title is not null
            && title.StartsWith(TitlePrefix, StringComparison.Ordinal)
            && long.TryParse(title.AsSpan(TitlePrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var generation)
            && generation == Interlocked.Read(ref _generation))
        {
            Volatile.Write(ref _playingGeneration, generation);
        }
    }

    /// <summary>64-byte aligned native pixel memory.</summary>
    private sealed class FrameBuffer
    {
        public byte* Pixels;
        public int Width;
        public int Height;
        public int Stride;
        public long Generation;
        private nuint _capacity;

        public void EnsureSize(int width, int height)
        {
            var stride = (width * 4 + StrideAlignment - 1) / StrideAlignment * StrideAlignment;
            var bytes = (nuint)stride * (nuint)height;
            if (bytes > _capacity)
            {
                Free();
                Pixels = (byte*)NativeMemory.AlignedAlloc(bytes, StrideAlignment);
                _capacity = bytes;
            }
            Width = width;
            Height = height;
            Stride = stride;
        }

        public void Free()
        {
            if (Pixels != null)
            {
                NativeMemory.AlignedFree(Pixels);
                Pixels = null;
                _capacity = 0;
            }
        }
    }
}
