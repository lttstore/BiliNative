using System.ComponentModel;
using BiliNative.App.Services;
using BiliNative.Network;
using Microsoft.UI.Dispatching;

namespace BiliNative.App.Player;

/// <summary>
/// Records the watch position in the account's history while logged in: when the first frame shows, every 15 seconds
/// while it plays, on pause, before another video or part replaces the current one, when the window hides and when
/// the application exits. Nothing is recorded for a part before its first frame: playback resumes from the recorded
/// position, which a report of the beginning would erase. A part played to its end is recorded as finished (-1), which the web and mobile clients show as
/// watched and start from the beginning. Downloaded files are reported too once their details have loaded. A failed
/// report is logged and sent again with the next report.
/// At the same moments the position of a downloaded part is also recorded on this device
/// (<see cref="LocalWatchProgress"/>), logged in or not, which offline playback resumes from.
/// </summary>
internal sealed class WatchProgressReporter
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    /// <summary>The position the server records for a part watched to the end.</summary>
    private const long FinishedProgress = -1;

    /// <summary>
    /// How close to the duration the end has to be to count as finished; an end reached anywhere else is a stream
    /// that broke off.
    /// </summary>
    private const double FinishedTolerance = 5;

    private readonly PlayerViewModel _vm;
    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _timer;

    /// <summary>The part being watched and its latest position; kept while the view model resets for the next one.</summary>
    private (long Aid, long Cid, double Position, bool Finished, bool Started)? _current;

    /// <summary>The downloaded part being watched and its latest position, like <see cref="_current"/>.</summary>
    private (string Bvid, long Cid, double Position, bool Finished, bool Started)? _local;
    private (long Aid, long Cid, long Progress)? _lastSent;
    private Task _sending = Task.CompletedTask;

    public WatchProgressReporter(PlayerViewModel vm, DispatcherQueue dispatcher)
    {
        _vm = vm;
        _dispatcher = dispatcher;
        _timer = dispatcher.CreateTimer();
        _timer.Interval = Interval;
        _timer.IsRepeating = true;
        _timer.Tick += (_, _) => Report();
        vm.PropertyChanged += OnViewModelChanged;
        vm.PlaybackEnded += OnPlaybackEnded;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerViewModel.Request):
                // The view model clears the details and position right after this; report the part that is leaving.
                Report();
                _current = null;
                _local = _vm.Request is { LocalFile: not null, Cid: > 0 } local
                    ? (local.Bvid, local.Cid, 0, false, false)
                    : null;
                _timer.Stop();
                break;
            case nameof(PlayerViewModel.Detail):
            case nameof(PlayerViewModel.CurrentCid):
                // The details are also replaced when the play URL lists its qualities; only a new part starts over.
                if (_vm.Detail is { } detail && _vm.CurrentCid > 0 && (_current?.Aid != detail.Aid || _current?.Cid != _vm.CurrentCid))
                {
                    _current = (detail.Aid, _vm.CurrentCid, _vm.Position, false, false);
                    if (_vm.IsPlaying)
                    {
                        _timer.Start();
                    }
                }
                break;
            case nameof(PlayerViewModel.Position):
                if (_local is { } localPart && _vm.IsVideoReady)
                {
                    _local = localPart with
                    {
                        Position = _vm.Position,
                        Finished = localPart.Finished && _vm.Position >= localPart.Position - 1,
                        Started = true,
                    };
                    if (!localPart.Started)
                    {
                        Report();
                    }
                }
                if (_current is { } part && _vm.IsVideoReady)
                {
                    // A finished part stays finished until playback goes back (a seek or a loop).
                    _current = part with
                    {
                        Position = _vm.Position, Finished = part.Finished && _vm.Position >= part.Position - 1, Started = true,
                    };
                    if (!part.Started)
                    {
                        Report();
                    }
                }
                break;
            case nameof(PlayerViewModel.IsPlaying):
                Report();
                if (_vm.IsPlaying)
                {
                    _timer.Start();
                }
                else
                {
                    _timer.Stop();
                }
                break;
        }
    }

    private void OnPlaybackEnded()
    {
        var atEnd = false;
        if (_local is { } localPart && _vm.Duration > 0 && localPart.Position >= _vm.Duration - FinishedTolerance)
        {
            _local = localPart with { Finished = true };
            atEnd = true;
        }
        if (_current is { } part && _vm.Duration > 0 && part.Position >= _vm.Duration - FinishedTolerance)
        {
            _current = part with { Finished = true };
            atEnd = true;
        }
        if (atEnd)
        {
            Report();
        }
    }

    /// <summary>Records the position of a downloaded part and sends the current position unless it was just sent.</summary>
    public void Report()
    {
        if (_local is { Started: true } local)
        {
            LocalWatchProgress.Set(local.Bvid, local.Cid, local.Position, _vm.Duration, local.Finished);
        }
        if (_current is not { Started: true } part || !AccountService.IsLoggedIn)
        {
            return;
        }
        var progress = part.Finished ? FinishedProgress : (long)Math.Max(0, Math.Floor(part.Position));
        var report = (part.Aid, part.Cid, progress);
        if (_lastSent == report)
        {
            return;
        }
        _lastSent = report;
        _sending = SendAsync(report);
    }

    /// <summary>Sends the current position and waits up to <paramref name="timeout"/> for the request to finish.</summary>
    public void Flush(TimeSpan timeout)
    {
        Report();
        // The request completes off the UI thread, so blocking this thread does not hold it up.
        try
        {
            _sending.Wait(timeout);
        }
        catch (AggregateException)
        {
        }
    }

    private async Task SendAsync((long Aid, long Cid, long Progress) report)
    {
        try
        {
            await App.Bili.Interaction.ReportProgressAsync(report.Aid, report.Cid, report.Progress).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is BiliApiException or HttpRequestException or TaskCanceledException)
        {
            AppLog.Write("history", $"progress report av{report.Aid}/{report.Cid} at {report.Progress}s failed: {ex.Message}");
            // Not sent: the next report sends this position again even when it has not moved.
            _dispatcher.TryEnqueue(() =>
            {
                if (_lastSent == report)
                {
                    _lastSent = null;
                }
            });
        }
    }
}
