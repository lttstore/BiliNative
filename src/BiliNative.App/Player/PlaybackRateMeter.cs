using System.Diagnostics;
using BiliNative.Player;

namespace BiliNative.App.Player;

/// <summary>The frame rate of the picture over the second before a moment.</summary>
/// <param name="At">A <see cref="Stopwatch"/> timestamp.</param>
internal readonly record struct RateSample(long At, double Fps);

/// <summary>What a run of frame rates comes to.</summary>
/// <param name="AverageFps">Their mean.</param>
/// <param name="LowFps">The lowest of them.</param>
/// <param name="FrameMilliseconds">The mean time from one frame to the next.</param>
/// <param name="VariationPercent">Their standard deviation as a share of the mean.</param>
/// <param name="LastFps">The latest of them.</param>
internal readonly record struct RateStatistics(
    double AverageFps, double LowFps, double FrameMilliseconds, double VariationPercent, double LastFps);

/// <summary>
/// Measures the frame rate a player shows, while it is asked to: ten times a second it reads how far playback has
/// come, and how far that is from a second earlier, in frames, is the rate. Every frame is shown, so playback that
/// advances slower than time passes is frames that came late.
/// <para>
/// The player does not say when each frame is shown. The position it reports with its events arrives up to a few
/// frames late and several at once, and asking for the position often enough to time single frames holds playback
/// up, so the time from one frame to the next is known as a mean only.
/// </para>
/// <para>A pause, a seek or a wait for data ends a run of readings; rates are taken within one run.</para>
/// </summary>
internal sealed class PlaybackRateMeter : IDisposable
{
    /// <summary>How much of the past is kept.</summary>
    public static readonly TimeSpan History = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(100);

    /// <summary>The span a rate is taken over, and the shortest that gives one at the start of a run.</summary>
    private static readonly TimeSpan Span = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ShortestSpan = TimeSpan.FromMilliseconds(450);

    /// <summary>The frame rate of the video is read again every this many readings.</summary>
    private const int SourceEvery = 20;

    private readonly MpvPlayer _player;
    private readonly Timer _timer;
    private readonly Lock _gate = new();
    private readonly List<(long At, double Position)> _run = [];
    private readonly Queue<RateSample> _rates = new();
    private int _reading;
    private int _sinceSource = SourceEvery;
    private double _sourceFps;
    private double _speed = 1;
    private volatile bool _running;

    public PlaybackRateMeter(MpvPlayer player)
    {
        _player = player;
        _timer = new Timer(_ => Sample());
    }

    /// <summary>Whether the frame rate is being measured. Turning it on starts from nothing.</summary>
    public bool IsRunning
    {
        get => _running;
        set
        {
            if (_running == value)
            {
                return;
            }
            _running = value;
            lock (_gate)
            {
                _run.Clear();
                _rates.Clear();
                _sinceSource = SourceEvery;
            }
            try
            {
                _timer.Change(value ? Interval : Timeout.InfiniteTimeSpan, value ? Interval : Timeout.InfiniteTimeSpan);
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    /// <summary>The frame rate the video is shown at when every frame is on time: its own, times the playback speed.</summary>
    public double ExpectedFps
    {
        get
        {
            lock (_gate)
            {
                return _sourceFps * _speed;
            }
        }
    }

    public void Dispose()
    {
        _running = false;
        _timer.Dispose();
    }

    /// <summary>The rates of the last <see cref="History"/>, oldest first.</summary>
    public RateSample[] Read()
    {
        lock (_gate)
        {
            Trim(Stopwatch.GetTimestamp());
            return [.. _rates];
        }
    }

    /// <summary>Null for no rates.</summary>
    public static RateStatistics? Summarize(ReadOnlySpan<RateSample> rates)
    {
        if (rates.Length == 0)
        {
            return null;
        }
        double sum = 0;
        var low = double.MaxValue;
        foreach (var rate in rates)
        {
            sum += rate.Fps;
            low = Math.Min(low, rate.Fps);
        }
        var mean = sum / rates.Length;
        double squares = 0;
        foreach (var rate in rates)
        {
            squares += (rate.Fps - mean) * (rate.Fps - mean);
        }
        return mean <= 0
            ? new RateStatistics(0, 0, 0, 0, rates[^1].Fps)
            : new RateStatistics(mean, low, 1000 / mean, Math.Sqrt(squares / rates.Length) / mean * 100, rates[^1].Fps);
    }

    private void Sample()
    {
        // The player answers late while it is held up; readings do not pile up behind one that waits.
        if (!_running || Interlocked.Exchange(ref _reading, 1) != 0)
        {
            return;
        }
        try
        {
            if (_sinceSource >= SourceEvery)
            {
                // Streams in fragments do not state a frame rate; the one their timestamps come to stands in.
                var fps = _player.GetPropertyDouble("container-fps") ?? _player.GetPropertyDouble("estimated-vf-fps") ?? 0;
                var speed = _player.GetPropertyDouble("speed") ?? 1;
                lock (_gate)
                {
                    _sourceFps = fps;
                    _speed = speed;
                    _sinceSource = 0;
                }
            }
            _sinceSource++;
            var idle = _player.GetPropertyString("core-idle") != "no";
            var position = _player.GetPropertyDouble("time-pos");
            var now = Stopwatch.GetTimestamp();
            lock (_gate)
            {
                if (!_running)
                {
                    return;
                }
                if (idle || position is not { } at || _sourceFps <= 0)
                {
                    _run.Clear();
                    return;
                }
                if (_run.Count > 0)
                {
                    var (lastAt, last) = _run[^1];
                    var advanced = at - last;
                    var passed = Stopwatch.GetElapsedTime(lastAt, now).TotalSeconds;
                    if (advanced < 0 || advanced > passed * Math.Max(_speed, 1) * 1.5 + 0.25)
                    {
                        // A seek.
                        _run.Clear();
                    }
                }
                _run.Add((now, at));
                _run.RemoveAll(reading => Stopwatch.GetElapsedTime(reading.At, now) > Span + Interval);

                // Against the reading nearest to a span ago.
                var from = _run[0];
                foreach (var reading in _run)
                {
                    if (Stopwatch.GetElapsedTime(reading.At, now) >= Span)
                    {
                        from = reading;
                    }
                }
                var span = Stopwatch.GetElapsedTime(from.At, now);
                if (span >= ShortestSpan)
                {
                    _rates.Enqueue(new RateSample(now, (at - from.Position) * _sourceFps / span.TotalSeconds));
                }
                Trim(now);
            }
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            Volatile.Write(ref _reading, 0);
        }
    }

    private void Trim(long now)
    {
        while (_rates.TryPeek(out var oldest) && Stopwatch.GetElapsedTime(oldest.At, now) > History)
        {
            _rates.Dequeue();
        }
    }
}
