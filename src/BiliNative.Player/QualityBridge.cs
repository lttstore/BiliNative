using System.Diagnostics;

namespace BiliNative.Player;

/// <summary>
/// Keeps the picture moving while the player changes its video stream. Selecting another video track leaves the
/// audio alone but stops the picture until the new stream is opened and decoded up to the playback position. For
/// that time a second, video-only player shows the new stream in a window laid over the first: it is parked, paused, on a frame the main player will reach
/// shortly and released when the main player's audio clock gets there, so both show the same frames and the
/// cover can go on and come off at any moment without a jump. Its clock is the system's, which over the few
/// seconds it is on screen stays within a fraction of a frame of the audio clock.
/// </summary>
public sealed class QualityBridge : IDisposable
{
    /// <summary>How far ahead of the playback position the second player is parked, at speed 1.</summary>
    private const double LeadSeconds = 2.5;

    /// <summary>Each attempt that was not ready in time parks this much further ahead than the one before.</summary>
    private const double LeadGrowth = 1.6;
    private const int MaximumAttempts = 4;

    /// <summary>Parked with less than this left (at speed 1), the release would be too tight to time.</summary>
    private const double MinimumMarginSeconds = 0.15;

    /// <summary>
    /// What the second player must have buffered past the frame it is parked on to be released. It had the lead
    /// to fetch it; a stream that arrives slower than this cannot be played at this connection's pace, and the
    /// main player, which opens the same stream next, would not catch up with the playback position.
    /// </summary>
    private const double MinimumBufferSeconds = 3;

    /// <summary>The whole preparation may take this long before the switch is given up.</summary>
    private static readonly TimeSpan PrepareTimeout = TimeSpan.FromSeconds(15);

    /// <summary>After its release the second player runs this long before it is shown, so its frames flow.</summary>
    private static readonly TimeSpan SettleTime = TimeSpan.FromMilliseconds(100);

    private static readonly string[] CopiedProperties =
    [
        "video-aspect-override", "video-margin-ratio-left", "video-margin-ratio-top", "video-margin-ratio-right",
        "video-margin-ratio-bottom", "sub-visibility", "framedrop",
    ];

    private readonly MpvPlayer _main;
    private readonly string _userAgent;
    private readonly string _referer;
    private readonly Action<string>? _log;
    private readonly IReadOnlyList<KeyValuePair<string, string>>? _options;
    private readonly string[] _copied;
    private readonly Lock _gate = new();

    /// <summary>One preparation at a time: a cancelled one has stopped the player before the next loads into it.</summary>
    private readonly Lock _startGate = new();
    private MpvPlayer? _player;
    private TaskCompletionSource<bool>? _restart;
    private bool _mirrored;
    private bool _disposed;

    /// <param name="main">The player whose stream change is bridged.</param>
    /// <param name="log">Receives a line for each stage, for the playback log.</param>
    /// <param name="options">Extra mpv options of the second player.</param>
    /// <param name="copiedProperties">
    /// Properties, beyond the shape of the picture, that the second player takes over from the main one each time
    /// it stands in, so that both render alike.
    /// </param>
    public QualityBridge(
        MpvPlayer main, string userAgent, string referer, Action<string>? log = null,
        IReadOnlyList<KeyValuePair<string, string>>? options = null, IEnumerable<string>? copiedProperties = null)
    {
        _log = log;
        _options = options;
        _copied = [.. CopiedProperties, .. copiedProperties ?? []];
        _main = main;
        _userAgent = userAgent;
        _referer = referer;
    }

    /// <summary>
    /// Loads <paramref name="url"/> into the second player, rendering into <paramref name="window"/>, and starts
    /// it in step with the main player. Returns true once it plays the frames the main player shows; false when
    /// the stream could not be made ready in time. Nothing of the main player is touched.
    /// </summary>
    /// <param name="mirrored">The main player flips the picture horizontally.</param>
    public Task<bool> StartAsync(nint window, string url, bool mirrored, CancellationToken token) =>
        Task.Run(() => Start(window, url, mirrored, token), token);

    /// <summary>Position of the frame the second player shows; null while it has nothing loaded.</summary>
    public double? Position
    {
        get
        {
            lock (_gate)
            {
                return _disposed ? null : _player?.GetPropertyDouble("time-pos");
            }
        }
    }

    /// <summary>Stops the second player; its window keeps the last frame until it is hidden.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            if (!_disposed)
            {
                _player?.Stop();
            }
        }
    }

    public void Dispose()
    {
        MpvPlayer? player;
        lock (_gate)
        {
            _disposed = true;
            player = _player;
            _player = null;
        }
        player?.Dispose();
    }

    private bool Start(nint window, string url, bool mirrored, CancellationToken token)
    {
        lock (_startGate)
        {
            token.ThrowIfCancellationRequested();
            var player = EnsurePlayer(window);
            if (player is null)
            {
                return false;
            }
            var inStep = false;
            try
            {
                inStep = Start(player, url, mirrored, token);
                return inStep;
            }
            finally
            {
                if (!inStep)
                {
                    player.Stop();
                }
            }
        }
    }

    private bool Start(MpvPlayer player, string url, bool mirrored, CancellationToken token)
    {
        var started = Stopwatch.GetTimestamp();

        var speed = _main.GetPropertyDouble("speed") ?? 1;
        foreach (var name in _copied)
        {
            if (_main.GetPropertyString(name) is { } value)
            {
                player.SetProperty(name, value);
            }
        }
        player.SetSpeed(speed);
        if (mirrored != _mirrored)
        {
            _mirrored = mirrored;
            player.CommandAsync("vf", mirrored ? "add" : "remove", "@mirror:hflip");
        }
        // What the main player draws over the picture (the danmaku script) has to be on the cover as well.
        var subtitles = _main.GetPropertyString("current-tracks/sub/external-filename") is { Length: > 0 } script ? new[] { script } : null;

        var lead = LeadSeconds * speed;
        double parked = 0;
        for (var attempt = 1; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (MainClock() is not { } clock)
            {
                return false;
            }
            var target = clock.Position + lead;
            var restart = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _restart, restart);
            if (attempt == 1)
            {
                player.Load(new MediaSource(url, null, target, StartPaused: true) { SubtitleFiles = subtitles });
            }
            else
            {
                player.Seek(target);
            }

            var left = PrepareTimeout - Stopwatch.GetElapsedTime(started);
            if (left <= TimeSpan.Zero || !restart.Task.Wait(left, token) || !restart.Task.Result)
            {
                _log?.Invoke($"stream not ready after {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms");
                return false;
            }
            parked = player.GetPropertyDouble("time-pos") ?? target;
            if (MainClock() is not { } now)
            {
                return false;
            }
            var ahead = parked - now.Position;
            if (ahead >= (MinimumMarginSeconds + 0.5) * speed)
            {
                // Read on for most of the lead, then see how much arrived.
                var wait = TimeSpan.FromSeconds(ahead / speed - 0.5);
                if (token.WaitHandle.WaitOne(wait))
                {
                    token.ThrowIfCancellationRequested();
                }
                var buffered = player.GetPropertyDouble("demuxer-cache-duration") ?? 0;
                if (buffered >= MinimumBufferSeconds || player.GetPropertyString("demuxer-cache-idle") == "yes")
                {
                    break;
                }
                _log?.Invoke(FormattableString.Invariant($"only {buffered:0.0}s buffered {ahead:0.0}s after parking"));
            }
            if (attempt == MaximumAttempts)
            {
                _log?.Invoke("stream arrives too slowly to take over");
                return false;
            }
            lead *= LeadGrowth;
        }

        // Release on the frame it is parked on, at the moment the main player's audio reaches it.
        if (MainClock() is not { } sample)
        {
            return false;
        }
        var due = sample.At + (long)((parked - sample.Position) / speed * Stopwatch.Frequency);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var ticks = due - Stopwatch.GetTimestamp();
            if (ticks <= 0)
            {
                break;
            }
            if (ticks > Stopwatch.Frequency / 200)
            {
                Thread.Sleep(1);
            }
            else
            {
                Thread.SpinWait(50);
            }
        }
        player.Play();
        var late = Stopwatch.GetElapsedTime(due).TotalMilliseconds;
        token.WaitHandle.WaitOne(SettleTime);
        token.ThrowIfCancellationRequested();
        _log?.Invoke(FormattableString.Invariant(
            $"in step at {parked:0.000}s after {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms (released {late:0.0} ms late)"));
        return true;
    }

    /// <summary>
    /// The position of the main player with the time it was read at. The audio clock runs evenly between frames;
    /// a file without audio only has the position of its last frame. The quickest of a few reads is kept: a read
    /// waits for mpv's playback loop, and the wait is the error of the pair.
    /// </summary>
    private (long At, double Position)? MainClock()
    {
        (long At, double Position)? best = null;
        var bestCost = long.MaxValue;
        for (var i = 0; i < 3; i++)
        {
            var before = Stopwatch.GetTimestamp();
            var position = _main.GetPropertyDouble("audio-pts") ?? _main.GetPropertyDouble("time-pos");
            var after = Stopwatch.GetTimestamp();
            if (position is { } value && after - before < bestCost)
            {
                bestCost = after - before;
                best = (before + (after - before) / 2, value);
            }
        }
        return best;
    }

    private MpvPlayer? EnsurePlayer(nint window)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return null;
            }
            if (_player is not null)
            {
                return _player;
            }
            var player = MpvPlayer.Create(window,
            [
                // Picture only, landing exactly on the frame asked for; it is on screen for seconds, so it reads
                // little ahead and leaves the connection to the main player.
                new("aid", "no"),
                new("sid", "auto"),
                new("hr-seek", "yes"),
                new("demuxer-max-bytes", "48MiB"),
                new("demuxer-max-back-bytes", "1MiB"),
                new("demuxer-readahead-secs", "8"),
                new("cache-pause", "no"),
                .. _options ?? [],
            ]);
            player.SetHttpHeaders(_userAgent, _referer);
            player.PlaybackRestarted += () => Volatile.Read(ref _restart)?.TrySetResult(true);
            player.FileEnded += (reason, error) =>
            {
                if (reason == EndReason.Error)
                {
                    _log?.Invoke($"stream error: {error}");
                    Volatile.Read(ref _restart)?.TrySetResult(false);
                }
            };
            return _player = player;
        }
    }
}
