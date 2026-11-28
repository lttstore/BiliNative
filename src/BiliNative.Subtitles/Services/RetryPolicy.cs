namespace BiliNative.Subtitles.Services;

/// <summary>
/// Retries transient service failures with exponential backoff and jitter. A delay the service asks for
/// (<see cref="SubtitleServiceException.RetryAfter"/>) is waited for at least; permanent failures are not retried.
/// </summary>
public sealed class RetryPolicy
{
    /// <summary>Attempts in total, the first included.</summary>
    public int MaxAttempts { get; init; } = 4;

    public TimeSpan BaseDelay { get; init; } = TimeSpan.FromSeconds(1);

    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Waits between attempts; replaceable so that tests run without real delays.</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    /// <summary>Random factor in [0, 1) used for jitter; replaceable for deterministic tests.</summary>
    public Func<double> Random { get; init; } = System.Random.Shared.NextDouble;

    /// <summary>Called before each wait with the attempt that failed (1-based), the failure and the delay.</summary>
    public Action<int, SubtitleServiceException, TimeSpan>? Retrying { get; init; }

    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await action(cancellationToken).ConfigureAwait(false);
            }
            catch (SubtitleServiceException ex) when (ex.IsTransient && attempt < MaxAttempts)
            {
                var delay = DelayFor(attempt, ex);
                Retrying?.Invoke(attempt, ex, delay);
                await Delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Backoff after the <paramref name="attempt"/>-th failure: base × 2^(attempt-1), ±20 %, capped; at least Retry-After.</summary>
    public TimeSpan DelayFor(int attempt, SubtitleServiceException failure)
    {
        var exponential = BaseDelay.TotalMilliseconds * Math.Pow(2, attempt - 1);
        var jittered = exponential * (0.8 + 0.4 * Random());
        var delay = TimeSpan.FromMilliseconds(Math.Min(jittered, MaxDelay.TotalMilliseconds));
        return failure.RetryAfter is { } requested && requested > delay ? requested : delay;
    }
}
