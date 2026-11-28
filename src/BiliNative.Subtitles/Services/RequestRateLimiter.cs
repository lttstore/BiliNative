using System.Diagnostics;

namespace BiliNative.Subtitles.Services;

/// <summary>Spaces requests to one service at least <c>60 / requestsPerMinute</c> seconds apart, in arrival order.</summary>
public sealed class RequestRateLimiter
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TimeSpan _interval;
    private readonly Func<TimeSpan> _now;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private TimeSpan? _last;

    /// <param name="now">Monotonic clock; defaults to <see cref="Stopwatch"/>.</param>
    /// <param name="delay">Wait function; defaults to <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</param>
    public RequestRateLimiter(int requestsPerMinute, Func<TimeSpan>? now = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(requestsPerMinute);
        _interval = TimeSpan.FromMinutes(1) / requestsPerMinute;
        _now = now ?? (() => Stopwatch.GetElapsedTime(0));
        _delay = delay ?? Task.Delay;
    }

    public TimeSpan Interval => _interval;

    /// <summary>Returns once this request may be sent.</summary>
    public async Task WaitAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_last is { } last)
            {
                var wait = last + _interval - _now();
                if (wait > TimeSpan.Zero)
                {
                    await _delay(wait, cancellationToken).ConfigureAwait(false);
                }
            }

            _last = _now();
        }
        finally
        {
            _gate.Release();
        }
    }
}
