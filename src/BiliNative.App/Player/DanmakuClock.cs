using System.Diagnostics;

namespace BiliNative.App.Player;

/// <summary>What the player is doing at one instant, as the danmaku layer needs it.</summary>
/// <param name="HasPosition">False until the player has reported a position for the current file.</param>
/// <param name="Position">Playback position in seconds, extrapolated to the instant while <paramref name="Running"/>.</param>
/// <param name="Running">The picture is advancing.</param>
/// <param name="Rate">Playback speed.</param>
/// <param name="Held">
/// Playback is stopped on purpose (paused, seeking, no file) rather than found stalled, so <paramref name="Position"/>
/// is exact and not about to be caught up with.
/// </param>
internal readonly record struct DanmakuClockState(bool HasPosition, double Position, bool Running, double Rate, bool Held);

/// <summary>
/// Turns the player's position reports, which arrive once per video frame, into a continuous playback clock: the
/// last reported position carried forward by the time since the report at the playback speed. Reports and state
/// changes come from the player's event thread; the clock is read from the UI thread.
/// </summary>
internal sealed class DanmakuClock
{
    /// <summary>
    /// Longest gap between two position reports of a picture that is advancing. A longer one means playback has
    /// stalled without saying so, as it does while a stream is swapped.
    /// </summary>
    private static readonly long StallTicks = Stopwatch.Frequency * 3 / 10;

    private readonly Lock _sync = new();
    private double _position;
    private long _reportedAt;
    private bool _hasPosition;
    private bool _fileLoaded;
    private bool _paused;
    private bool _buffering;
    private bool _seeking;
    private double _rate = 1;

    /// <summary>Raised on the reporting thread when playback starts, stops or jumps, so the reader need not wait for its next poll.</summary>
    public event Action? Changed;

    public void ReportPosition(double seconds)
    {
        lock (_sync)
        {
            _position = seconds;
            _reportedAt = Stopwatch.GetTimestamp();
            _hasPosition = _fileLoaded;
        }
    }

    public void ReportFileLoaded()
    {
        lock (_sync)
        {
            _fileLoaded = true;
            // The position of the previous file says nothing about this one.
            _hasPosition = false;
        }
    }

    public void ReportFileEnded()
    {
        lock (_sync)
        {
            _fileLoaded = false;
        }
        Changed?.Invoke();
    }

    public void ReportPaused(bool paused) => Set(ref _paused, paused);

    public void ReportBuffering(bool buffering) => Set(ref _buffering, buffering);

    public void ReportSeeking(bool seeking) => Set(ref _seeking, seeking);

    public void ReportRate(double rate)
    {
        lock (_sync)
        {
            _rate = rate > 0 ? rate : 1;
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Forgets the position: a different part is about to play, and what the file that is still open reports
    /// until then does not belong to it.
    /// </summary>
    public void Reset()
    {
        lock (_sync)
        {
            _hasPosition = false;
            _fileLoaded = false;
        }
        Changed?.Invoke();
    }

    /// <summary>The state at <paramref name="timestamp"/> (<see cref="Stopwatch.GetTimestamp"/>).</summary>
    public DanmakuClockState Read(long timestamp)
    {
        lock (_sync)
        {
            if (!_hasPosition)
            {
                return new DanmakuClockState(false, 0, false, _rate, true);
            }
            var held = _paused || _seeking || !_fileLoaded;
            var age = timestamp - _reportedAt;
            var running = !held && !_buffering && age < StallTicks;
            var position = running ? _position + (Math.Max(0, age) / (double)Stopwatch.Frequency * _rate) : _position;
            return new DanmakuClockState(true, position, running, _rate, held);
        }
    }

    private void Set(ref bool field, bool value)
    {
        lock (_sync)
        {
            field = value;
        }
        Changed?.Invoke();
    }
}
