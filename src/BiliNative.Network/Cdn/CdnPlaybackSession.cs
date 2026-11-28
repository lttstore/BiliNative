using BiliNative.Network.Media;
using BiliNative.Network.Models;

namespace BiliNative.Network.Cdn;

/// <summary>
/// Routing state of one playback (one video/audio pair): the URLs to play, the ordered fallbacks, benchmark
/// results and stall recovery. Thread-safe. Dispose when playback ends to cancel background probes.
/// </summary>
public sealed class CdnPlaybackSession : IDisposable
{
    private readonly CdnOptimizer _optimizer;
    private readonly CdnProber _prober;
    private readonly DashStream _video;
    private readonly DashStream? _audio;
    private readonly PlayUrlInfo? _playUrl;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _gate = new();
    private readonly Dictionary<string, CdnBenchmarkResult> _results = new(StringComparer.Ordinal);
    private readonly HashSet<string> _failedHosts = new(StringComparer.Ordinal);
    private List<string> _stalledHosts = [];
    private List<CdnCandidate> _candidates = [];
    private CdnRoute _current;
    private CdnDecision _decision;
    private bool _refreshRecommended;
    private Task<CdnRefreshOutcome>? _refreshTask;
    private Task _startupProbes = Task.CompletedTask;
    private DateTimeOffset? _lastStallAt;
    private string? _lastStallHost;
    private int _recoveryCount;

    internal CdnPlaybackSession(CdnOptimizer optimizer, CdnProber prober, DashStream video, DashStream? audio, PlayUrlInfo? playUrl)
    {
        _optimizer = optimizer;
        _prober = prober;
        _video = video;
        _audio = audio;
        _playUrl = playUrl;
        OriginRoute = new CdnRoute
        {
            Host = CdnUrl.HostOf(video.BaseUrl) ?? string.Empty,
            VideoUrl = video.BaseUrl,
            AudioUrl = audio?.BaseUrl,
            IsOrigin = true,
        };
        _current = OriginRoute;
    }

    /// <summary>Mode the session was prepared in.</summary>
    public CdnMode Mode { get; private set; }

    /// <summary>Route to play now.</summary>
    public CdnRoute Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public string VideoUrl => Current.VideoUrl;

    public string? AudioUrl => Current.AudioUrl;

    /// <summary>How <see cref="Current"/> was chosen.</summary>
    public CdnDecision Decision
    {
        get
        {
            lock (_gate)
            {
                return _decision;
            }
        }
    }

    /// <summary>The playurl base URLs unchanged.</summary>
    public CdnRoute OriginRoute { get; }

    /// <summary>
    /// True when the route came from a stale or stage-1-only result. Call <see cref="RefreshAsync"/> once playback
    /// is healthy (for example 10 s of demuxer cache), so the benchmark does not compete with startup.
    /// </summary>
    public bool RefreshRecommended
    {
        get
        {
            lock (_gate)
            {
                return _refreshRecommended;
            }
        }
    }

    /// <summary>Time spent in <see cref="CdnOptimizer.PrepareAsync(DashStream, DashStream?, PlayUrlInfo?, CancellationToken)"/>.</summary>
    public TimeSpan PrepareElapsed { get; internal set; }

    public int RecoveryCount
    {
        get
        {
            lock (_gate)
            {
                return _recoveryCount;
            }
        }
    }

    /// <summary>Every candidate considered for the current streams, with exclusion reasons.</summary>
    public IReadOnlyList<CdnCandidate> Candidates
    {
        get
        {
            lock (_gate)
            {
                return _candidates.ToList();
            }
        }
    }

    /// <summary>Results measured in this session: usable ones best first, then failures.</summary>
    public IReadOnlyList<CdnBenchmarkResult> Results
    {
        get
        {
            lock (_gate)
            {
                var ranked = CdnSelection.Rank(_results.Values);
                ranked.AddRange(_results.Values.Except(ranked).OrderBy(r => r.Host, StringComparer.Ordinal));
                return ranked;
            }
        }
    }

    /// <summary>Ordered alternatives to <see cref="Current"/>: measured hosts, recently healthy hosts, origin, issued backups.</summary>
    public IReadOnlyList<CdnRoute> FallbackRoutes
    {
        get
        {
            var options = _optimizer.Options;
            lock (_gate)
            {
                return FallbackRoutesLocked(options);
            }
        }
    }

    /// <summary>Hosts of <see cref="FallbackRoutes"/>.</summary>
    public IReadOnlyList<string> FallbackHosts => FallbackRoutes.Select(r => r.Host).ToList();

    /// <summary>Completes when cold-start probes still running after the startup budget have finished.</summary>
    public Task StartupProbesCompletion
    {
        get
        {
            lock (_gate)
            {
                return _startupProbes;
            }
        }
    }

    /// <summary>
    /// Runs the full two-stage benchmark (stage 1 on up to 8 hosts, stage 2 on the 3 fastest) and stores the result
    /// for later playbacks. With <paramref name="recovery"/> (after <see cref="CdnStallAction.FellBackToOrigin"/>),
    /// recently stalled hosts are avoided and <see cref="Current"/> moves to the winner; otherwise it is unchanged and
    /// <see cref="CdnRefreshOutcome.Recommended"/> is advisory. Concurrent calls share one run.
    /// </summary>
    /// <exception cref="InvalidOperationException">No candidate can serve the video stream.</exception>
    public Task<CdnRefreshOutcome> RefreshAsync(bool recovery = false, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_refreshTask is { IsCompleted: false } running)
            {
                return running;
            }

            _refreshTask = RefreshCoreAsync(recovery, cancellationToken);
            return _refreshTask;
        }
    }

    /// <summary>
    /// Reports that playback stalled on <see cref="Current"/> (empty buffer, or <see cref="CdnStallDetector"/> fired).
    /// In <see cref="CdnMode.Auto"/> moves to the best host measured in this session (or measured healthy recently
    /// by another playback) that has not stalled recently; with none left, to the issued URLs.
    /// </summary>
    public CdnStallDecision ReportStall()
    {
        var options = _optimizer.Options;
        CdnStallDecision decision;
        lock (_gate)
        {
            if (options.Mode != CdnMode.Auto || Mode != CdnMode.Auto)
            {
                return new CdnStallDecision(CdnStallAction.Inactive, null, _current.Host, TimeSpan.Zero, false, _recoveryCount);
            }

            if (_refreshTask is { IsCompleted: false })
            {
                return new CdnStallDecision(CdnStallAction.BenchmarkRunning, null, _current.Host, options.MinimumRecoveryInterval, false, _recoveryCount);
            }

            var now = _optimizer.Time.GetUtcNow();
            var fromHost = _current.Host;
            if (_lastStallAt is { } lastAt)
            {
                var elapsed = now - lastAt;
                var sameHost = fromHost == _lastStallHost ? options.SameHostStallCooldown - elapsed : TimeSpan.Zero;
                var grace = options.MinimumRecoveryInterval - elapsed;
                var remaining = sameHost > grace ? sameHost : grace;
                if (remaining > TimeSpan.Zero)
                {
                    return new CdnStallDecision(CdnStallAction.Cooldown, null, fromHost, remaining, false, _recoveryCount);
                }
            }

            _lastStallAt = now;
            _lastStallHost = fromHost;
            _stalledHosts = CdnSelection.RetainRecentStalledHosts([.. _stalledHosts, fromHost], options.MaxBenchmarkHosts);
            _optimizer.RecordFailure(fromHost, playbackStall: true);

            // Measured hosts only: this session's results first, then hosts measured healthy recently elsewhere.
            var route = MeasuredRoutesLocked(options, new HashSet<string>(StringComparer.Ordinal) { fromHost }).FirstOrDefault();
            if (route is not null)
            {
                SetCurrentLocked(route, CdnDecision.Recovery);
                _recoveryCount++;
                if (route.Benchmark is { Ok: true } measured)
                {
                    _optimizer.SetAutoBest(measured);
                }

                decision = new CdnStallDecision(CdnStallAction.Switched, route, fromHost, TimeSpan.Zero, false, _recoveryCount);
            }
            else if (!_current.IsOrigin && !_stalledHosts.Contains(OriginRoute.Host))
            {
                SetCurrentLocked(OriginRoute, CdnDecision.Recovery);
                _recoveryCount++;
                decision = new CdnStallDecision(CdnStallAction.FellBackToOrigin, OriginRoute, fromHost, TimeSpan.Zero, true, _recoveryCount);
            }
            else
            {
                decision = new CdnStallDecision(CdnStallAction.NoAlternative, null, fromHost, TimeSpan.Zero, true, _recoveryCount);
            }
        }

        options.Log?.Invoke($"cdn: stall on {decision.FromHost}: {decision.Action} -> {decision.Route?.Host ?? "-"}");
        return decision;
    }

    /// <summary>
    /// Marks <see cref="Current"/> as failed (the URL did not open or returned an error) and moves to the next
    /// fallback route not yet failed in this session. Returns null when every route has failed.
    /// </summary>
    public CdnRoute? NextHost()
    {
        var options = _optimizer.Options;
        lock (_gate)
        {
            var failed = _current.Host;
            _failedHosts.Add(failed);
            _optimizer.RecordFailure(failed, playbackStall: false);
            var next = FallbackRoutesLocked(options).FirstOrDefault(r => !_failedHosts.Contains(r.Host));
            if (next is null)
            {
                return null;
            }

            SetCurrentLocked(next, CdnDecision.Recovery);
            _recoveryCount++;
            return next;
        }
    }

    /// <summary>Moves this playback to <paramref name="host"/> (manual pick). Returns null when the host cannot serve the streams.</summary>
    public CdnRoute? SwitchTo(string host)
    {
        var options = _optimizer.Options;
        var normalized = CdnUrl.NormalizeHost(host);
        var route = normalized is null ? null : BuildRoute(normalized, options, null);
        if (route is not null)
        {
            lock (_gate)
            {
                SetCurrentLocked(route, CdnDecision.Manual);
            }
        }

        return route;
    }

    /// <summary>
    /// Measures what the host being played delivers of another stream of the same video, by reading up to
    /// <paramref name="maxBytes"/> from around <paramref name="positionSeconds"/> for at most
    /// <paramref name="timeout"/>. Returns the rate in Mbit/s from the first body byte on, or null when the host
    /// cannot serve the stream or the request fails.
    /// </summary>
    public async Task<double?> ProbeStreamAsync(DashStream stream, double positionSeconds, int maxBytes, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var url = CdnUrl.ResolveForHost(stream, Current.Host);
        if (url is null)
        {
            return null;
        }

        // The byte offset of a position is only known from the index; the average bitrate lands near enough.
        var offset = (long)(Math.Max(positionSeconds, 0) * stream.Bandwidth / 8 * 0.8);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _cts.Token);
        linked.CancelAfter(timeout);
        var time = _optimizer.Time;
        long bytes = 0;
        long firstByteAt = 0;
        try
        {
            using var request = _prober.CreateRequest(url, CdnUrl.ProbeRange(offset, maxBytes));
            using var response = await _optimizer.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            if (response.StatusCode != System.Net.HttpStatusCode.PartialContent)
            {
                return null;
            }

            var buffer = new byte[64 * 1024];
            await using var body = await response.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
            firstByteAt = time.GetTimestamp();
            while (bytes < maxBytes)
            {
                var read = await body.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                bytes += read;
            }
        }
        catch (OperationCanceledException) when (firstByteAt != 0 && !cancellationToken.IsCancellationRequested && !_cts.IsCancellationRequested)
        {
            // Out of time: what arrived so far is the measurement.
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            return null;
        }

        var seconds = time.GetElapsedTime(firstByteAt).TotalSeconds;
        return seconds > 0 ? Math.Round(bytes * 8 / seconds / 1_000_000, 2) : null;
    }

    public void Dispose() => _cts.Cancel();

    /// <summary>Bitrate of the video in Mbit/s (0 when unknown): a host measured below it cannot keep playback fed.</summary>
    private double RequiredMbps => _video.Bandwidth / 1_000_000.0;

    internal async Task InitializeAsync(CdnOptions options, string? keepHost, CancellationToken cancellationToken)
    {
        Mode = options.Mode;
        var disabled = DisabledHosts(options);
        var candidates = BuildCandidates(options, currentHost: null);
        lock (_gate)
        {
            _candidates = candidates;
        }

        if (options.Mode == CdnMode.Off)
        {
            SetCurrent(OriginRoute, CdnDecision.Off);
            return;
        }

        if (options.Mode == CdnMode.Pinned)
        {
            var pinned = CdnUrl.NormalizeHost(options.PinnedHost);
            var route = pinned is null || disabled.Contains(pinned) ? null : BuildRoute(pinned, options, null);
            if (route is null)
            {
                options.Log?.Invoke($"cdn: pinned host '{options.PinnedHost}' cannot serve this stream; using issued URLs");
            }

            SetCurrent(route ?? OriginRoute, route is null ? CdnDecision.Origin : CdnDecision.Pinned);
            return;
        }

        _optimizer.RememberHosts(candidates.Where(c => c.Source == CdnCandidateSource.Playurl && c.Rewritable).Select(c => c.Host));

        if (CdnUrl.NormalizeHost(keepHost) is { } keep && !disabled.Contains(keep) && BuildRoute(keep, options, null) is { } kept)
        {
            SetCurrent(kept, CdnDecision.Kept);
            return;
        }

        var autoBest = _optimizer.AutoBest;
        if (autoBest is not null && !disabled.Contains(autoBest.Host) && BuildRoute(autoBest.Host, options, null) is { } cached)
        {
            var age = CdnSelection.ClassifyAge(autoBest.MeasuredAt, _optimizer.Time.GetUtcNow(), options.RefreshPolicy);
            if (age != CdnResultAge.Expired)
            {
                var stale = age == CdnResultAge.Stale || autoBest.Stage == CdnBenchmarkStage.Quick;
                SetCurrent(cached, stale ? CdnDecision.CachedStale : CdnDecision.Cached, refreshRecommended: stale);
                return;
            }
        }

        var window = CdnSelection.ChooseBenchmarkCandidates(candidates, autoBest?.Host, options.MaxBenchmarkHosts);
        var specs = window.Select(c => Spec(c, CdnBenchmarkStage.Quick, 0, options.QuickSampleBytes, options.QuickTimeout))
            .OfType<CdnProbeSpec>()
            .ToList();
        if (specs.Count == 0)
        {
            SetCurrent(OriginRoute, CdnDecision.Origin);
            return;
        }

        var tasks = _prober.Start(specs, options.StartupProbeConcurrency, _cts.Token);
        lock (_gate)
        {
            _startupProbes = SettleStartupProbesAsync(tasks);
        }

        if (options.StartupProbeBudget <= TimeSpan.Zero)
        {
            SetCurrent(OriginRoute, CdnDecision.Origin, refreshRecommended: true);
            return;
        }

        var completed = await WaitForQuorumAsync(tasks, options, cancellationToken).ConfigureAwait(false);
        MergeResults(completed);
        var best = CdnSelection.ChooseAuto(Trusted(completed, options), autoBest?.Host, options.MinimumImprovementRatio, _optimizer.StallPenalties());
        if (best is not null && BuildRoute(best.Host, options, best) is { } probed)
        {
            _optimizer.SetAutoBest(best);
            SetCurrent(probed, CdnDecision.Probed, refreshRecommended: true);
        }
        else
        {
            SetCurrent(OriginRoute, CdnDecision.Origin, refreshRecommended: true);
        }
    }

    /// <summary>
    /// The results selection may choose from: hosts whose playback failed within
    /// <see cref="CdnOptions.StallQuarantine"/> are left out while another host fast enough for the video remains.
    /// </summary>
    private IReadOnlyCollection<CdnBenchmarkResult> Trusted(IReadOnlyCollection<CdnBenchmarkResult> results, CdnOptions options)
    {
        var quarantined = CdnSelection.QuarantinedHosts(_optimizer.HealthSnapshot(), _optimizer.Time.GetUtcNow(), options.StallQuarantine);
        return CdnSelection.WithoutQuarantined(results, quarantined, RequiredMbps);
    }

    /// <summary>
    /// Waits until <see cref="CdnOptions.StartupProbeQuorum"/> probes succeeded, all finished, or the budget ran out.
    /// Equal-sized probes started together finish fastest-first, so the quorum already holds the top hosts.
    /// </summary>
    private async Task<List<CdnBenchmarkResult>> WaitForQuorumAsync(List<Task<CdnBenchmarkResult>> tasks, CdnOptions options, CancellationToken cancellationToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var deadline = Task.Delay(options.StartupProbeBudget, _optimizer.Time, budget.Token);
        var pending = new List<Task<CdnBenchmarkResult>>(tasks);
        var successes = 0;
        try
        {
            while (pending.Count > 0 && successes < Math.Max(options.StartupProbeQuorum, 1))
            {
                var any = Task.WhenAny(pending);
                if (await Task.WhenAny(any, deadline).ConfigureAwait(false) == deadline)
                {
                    break;
                }

                var done = await any.ConfigureAwait(false);
                pending.Remove(done);
                if (done.IsCompletedSuccessfully && done.Result.Ok)
                {
                    successes++;
                }
            }
        }
        finally
        {
            await budget.CancelAsync().ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return tasks.Where(t => t.IsCompletedSuccessfully).Select(t => t.Result).ToList();
    }

    private async Task SettleStartupProbesAsync(List<Task<CdnBenchmarkResult>> tasks)
    {
        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Session disposed: keep what already finished.
        }
        catch (Exception ex)
        {
            _optimizer.Options.Log?.Invoke($"cdn: startup probe failed ({ex.GetType().Name})");
        }

        var results = tasks.Where(t => t.IsCompletedSuccessfully).Select(t => t.Result).ToList();
        if (results.Count == 0)
        {
            return;
        }

        MergeResults(results);
        _optimizer.RecordBenchmark(results);
        PublishSnapshot();
    }

    private async Task<CdnRefreshOutcome> RefreshCoreAsync(bool recovery, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _cts.Token);
        var token = linked.Token;
        await StartupProbesCompletion.ConfigureAwait(false);

        var options = _optimizer.Options;
        var prober = _optimizer.CreateProber(options);
        var previousBest = _optimizer.AutoBest?.Host;
        string currentHost;
        lock (_gate)
        {
            currentHost = _current.Host;
            _stalledHosts = recovery ? CdnSelection.RetainRecentStalledHosts(_stalledHosts, options.RecentStallHostLimit) : [];
        }

        var candidates = BuildCandidates(options, currentHost);
        lock (_gate)
        {
            _candidates = candidates;
        }

        var window = CdnSelection.ChooseBenchmarkCandidates(candidates, previousBest, options.MaxBenchmarkHosts);
        var byHost = window.ToDictionary(c => c.Host, StringComparer.Ordinal);
        var quickSpecs = window.Select(c => Spec(c, CdnBenchmarkStage.Quick, 0, options.QuickSampleBytes, options.QuickTimeout))
            .OfType<CdnProbeSpec>()
            .ToList();
        if (quickSpecs.Count == 0)
        {
            throw new InvalidOperationException("No CDN candidate can serve this video stream.");
        }

        var quick = await Task.WhenAll(prober.Start(quickSpecs, options.QuickConcurrency, token)).ConfigureAwait(false);
        var sustainedSpecs = CdnSelection.Finalists(quick, options.SustainedFinalists)
            .Select(r => Spec(byHost[r.Host], CdnBenchmarkStage.Sustained, options.QuickSampleBytes, options.SustainedSampleBytes, options.SustainedTimeout))
            .OfType<CdnProbeSpec>()
            .ToList();
        var sustained = sustainedSpecs.Count == 0
            ? []
            : await Task.WhenAll(prober.Start(sustainedSpecs, options.SustainedConcurrency, token)).ConfigureAwait(false);

        var round = quick.ToDictionary(r => r.Host, StringComparer.Ordinal);
        foreach (var result in sustained)
        {
            var burst = round[result.Host];
            round[result.Host] = result with { QuickMbps = burst.Mbps, QuickTtfbMs = burst.TtfbMs };
        }

        var results = round.Values.ToList();
        MergeResults(results);
        _optimizer.RecordBenchmark(results);

        List<string> stalled;
        lock (_gate)
        {
            stalled = [.. _stalledHosts];
        }

        var trusted = Trusted(results, options);
        var penalties = _optimizer.StallPenalties();
        var best = recovery
            ? CdnSelection.SelectRecovery(trusted, null, stalled, penalties)
            : CdnSelection.ChooseAuto(trusted, previousBest, options.MinimumImprovementRatio, penalties);
        if (best is null && recovery)
        {
            lock (_gate)
            {
                _stalledHosts = [];
            }

            best = CdnSelection.ChooseAuto(trusted, previousBest, options.MinimumImprovementRatio, penalties);
        }

        if (best is not null && options.Mode == CdnMode.Auto)
        {
            _optimizer.SetAutoBest(best);
        }

        var recommended = (best is null ? null : BuildRoute(best.Host, options, best)) ?? OriginRoute;
        var changed = false;
        lock (_gate)
        {
            _refreshRecommended = false;
            if (recovery && options.Mode == CdnMode.Auto && recommended.VideoUrl != _current.VideoUrl)
            {
                SetCurrentLocked(recommended, CdnDecision.Benchmark);
                changed = true;
            }
        }

        PublishSnapshot();
        options.Log?.Invoke($"cdn: benchmark of {results.Count} hosts -> {recommended.Host}{(changed ? " (switched)" : string.Empty)}");
        return new CdnRefreshOutcome(recommended, changed, Results);
    }

    private List<CdnCandidate> BuildCandidates(CdnOptions options, string? currentHost)
    {
        var list = new List<CdnCandidate>();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);

        void Add(CdnCandidate? candidate)
        {
            if (candidate is null)
            {
                return;
            }

            if (index.TryGetValue(candidate.Host, out var i))
            {
                // A host seen first through an excluded URL becomes eligible if another issued URL qualifies.
                if (!list[i].IsEligible && candidate.IsEligible && candidate.Source == list[i].Source)
                {
                    list[i] = candidate;
                }

                return;
            }

            index[candidate.Host] = list.Count;
            list.Add(candidate);
        }

        if (!string.IsNullOrEmpty(currentHost))
        {
            Add(_current.Host == currentHost ? FromUrl(_current.VideoUrl, CdnCandidateSource.Current, options) : FromHost(currentHost, CdnCandidateSource.Current, label: null));
        }

        var issued = _video.AllUrls.Concat(_audio?.AllUrls ?? []).Concat(_playUrl?.AllStreamUrls ?? []);
        foreach (var url in issued)
        {
            Add(FromUrl(url, CdnCandidateSource.Playurl, options));
        }

        foreach (var host in options.CustomHosts)
        {
            Add(FromHost(host, CdnCandidateSource.Custom, null));
        }

        foreach (var builtin in options.BuiltinHosts)
        {
            Add(FromHost(builtin.Host, CdnCandidateSource.Builtin, builtin.Label));
        }

        foreach (var host in CdnSelection.LearnedHosts(_optimizer.HealthSnapshot()))
        {
            Add(FromHost(host, CdnCandidateSource.Learned, null));
        }

        var disabled = DisabledHosts(options);
        for (var i = 0; i < list.Count; i++)
        {
            var candidate = list[i];
            if (!candidate.IsEligible)
            {
                continue;
            }

            if (disabled.Contains(candidate.Host))
            {
                list[i] = candidate with { ExcludedReason = "disabled" };
            }
            else if (CdnUrl.ResolveForHost(_video, candidate.Host) is null)
            {
                list[i] = candidate with { ExcludedReason = candidate.Rewritable ? "no switchable URL in this stream" : "not issued for this stream" };
            }
        }

        return list;
    }

    private static CdnCandidate? FromUrl(string raw, CdnCandidateSource source, CdnOptions options)
    {
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var url))
        {
            return null;
        }

        var host = url.IdnHost.ToLowerInvariant();
        var kind = StreamHostExtractor.Classify(url);
        var exclusion = StreamHostExtractor.GetSwitchExclusion(url);
        if (exclusion == StreamSwitchExclusion.None)
        {
            return new CdnCandidate(host, source, kind, true, null);
        }

        if (exclusion == StreamSwitchExclusion.NotBilivideo && kind is StreamHostKind.ThirdParty or StreamHostKind.Upos)
        {
            return new CdnCandidate(host, source, kind, false, options.AllowIssuedThirdPartyHosts ? null : "third-party hosts disabled");
        }

        var display = url.IsDefaultPort ? host : $"{host}:{url.Port}";
        var reason = exclusion == StreamSwitchExclusion.NotBilivideo && kind == StreamHostKind.Pcdn ? "PCDN node" : Describe(exclusion);
        return new CdnCandidate(display, source, kind, false, reason);
    }

    private static CdnCandidate? FromHost(string raw, CdnCandidateSource source, string? label)
    {
        var host = CdnUrl.NormalizeHost(raw);
        if (host is null)
        {
            return null;
        }

        var kind = StreamHostExtractor.Classify(new Uri("https://" + host + "/"));
        var exclusion = StreamHostExtractor.GetHostExclusion(host);
        return new CdnCandidate(host, source, kind, exclusion == StreamSwitchExclusion.None, exclusion == StreamSwitchExclusion.None ? null : Describe(exclusion), label);
    }

    private static string Describe(StreamSwitchExclusion exclusion) => exclusion switch
    {
        StreamSwitchExclusion.UnsupportedScheme => "unsupported scheme",
        StreamSwitchExclusion.ExplicitPort => "explicit port (PCDN)",
        StreamSwitchExclusion.Mcdn => "MCDN node",
        StreamSwitchExclusion.NotMedia => "not a media URL",
        StreamSwitchExclusion.NotBilivideo => "not a *.bilivideo.com mirror",
        StreamSwitchExclusion.Redirector302 => "302 redirector",
        StreamSwitchExclusion.Mirror14b => "mirror14b",
        _ => exclusion.ToString(),
    };

    private CdnProbeSpec? Spec(CdnCandidate candidate, CdnBenchmarkStage stage, long offset, int length, TimeSpan timeout)
    {
        var url = CdnUrl.ResolveForHost(_video, candidate.Host);
        return url is null
            ? null
            : new CdnProbeSpec(candidate.Host, candidate.Source, url, _video.AllUrls.Contains(url), CdnUrl.ProbeRange(offset, length), stage, timeout);
    }

    private CdnRoute? BuildRoute(string host, CdnOptions options, CdnBenchmarkResult? benchmark)
    {
        if (!CdnUrl.IsRewriteTarget(host) && !options.AllowIssuedThirdPartyHosts && host != OriginRoute.Host)
        {
            return null;
        }

        var video = CdnUrl.ResolveForHost(_video, host);
        if (video is null)
        {
            return null;
        }

        var audio = _audio is null ? null : CdnUrl.ResolveForHost(_audio, host);
        var audioOnOrigin = _audio is not null && audio is null;
        audio ??= _audio?.BaseUrl;
        if (benchmark is null)
        {
            lock (_gate)
            {
                benchmark = _results.GetValueOrDefault(host);
            }
        }

        return new CdnRoute
        {
            Host = host,
            VideoUrl = video,
            AudioUrl = audio,
            IsOrigin = video == _video.BaseUrl && (_audio is null || audio == _audio.BaseUrl),
            Rewritten = !_video.AllUrls.Contains(video) || (_audio is not null && !_audio.AllUrls.Contains(audio!)),
            AudioOnOrigin = audioOnOrigin,
            Benchmark = benchmark,
        };
    }

    private List<CdnRoute> FallbackRoutesLocked(CdnOptions options)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { _current.Host };
        var routes = MeasuredRoutesLocked(options, seen);
        var disabled = DisabledHosts(options);

        void TryAdd(CdnRoute? route)
        {
            if (route is not null && seen.Add(route.Host))
            {
                routes.Add(route);
            }
        }

        TryAdd(OriginRoute);
        foreach (var backup in _video.BackupUrls)
        {
            if (CdnUrl.HostOf(backup) is { } host && !disabled.Contains(host))
            {
                TryAdd(BuildRoute(host, options, null));
            }
        }

        return routes;
    }

    /// <summary>
    /// Routes to hosts with a successful measurement, skipping <paramref name="seen"/> (which is extended),
    /// disabled and recently stalled hosts: this session's results best first, then hosts measured healthy within
    /// the hard TTL by other playbacks. A host measured slower than the video's bitrate is left out: moving a
    /// stalled playback there only adds a reload.
    /// </summary>
    private List<CdnRoute> MeasuredRoutesLocked(CdnOptions options, HashSet<string> seen)
    {
        var routes = new List<CdnRoute>();
        var disabled = DisabledHosts(options);
        var stalled = new HashSet<string>(_stalledHosts, StringComparer.Ordinal);
        var requiredMbps = RequiredMbps;

        void TryAdd(CdnRoute? route)
        {
            if (route is not null && seen.Add(route.Host))
            {
                routes.Add(route);
            }
        }

        var now = _optimizer.Time.GetUtcNow();
        var health = _optimizer.HealthSnapshot();
        var penalties = CdnSelection.StallPenalties(health, now, options.StallPenaltyHalfLife);
        foreach (var result in CdnSelection.Rank(_results.Values, penalties))
        {
            if (!disabled.Contains(result.Host) && !stalled.Contains(result.Host) && result.Mbps >= requiredMbps)
            {
                TryAdd(BuildRoute(result.Host, options, result));
            }
        }

        var healthy = health
            .Where(e => e.Value is { Successes: > 0, Mbps: > 0, LastTestedAt: { } tested } && now - tested < options.RefreshPolicy.HardTtl)
            .Where(e => !disabled.Contains(e.Key) && !stalled.Contains(e.Key) && !_results.ContainsKey(e.Key) && e.Value.Mbps >= requiredMbps)
            .OrderByDescending(e => e.Value.Mbps * penalties.GetValueOrDefault(e.Key, 1));
        foreach (var entry in healthy)
        {
            TryAdd(BuildRoute(entry.Key, options, null));
        }

        // Hosts that failed playback recently go last, whatever their benchmark says.
        var quarantined = CdnSelection.QuarantinedHosts(health, now, options.StallQuarantine);
        return quarantined.Count == 0 ? routes : [.. routes.OrderBy(r => quarantined.Contains(r.Host))];
    }

    private void MergeResults(IEnumerable<CdnBenchmarkResult> results)
    {
        lock (_gate)
        {
            foreach (var result in results)
            {
                _results[result.Host] = result;
            }
        }
    }

    private void PublishSnapshot()
    {
        var results = Results;
        var best = CdnSelection.SelectBest(results);
        _optimizer.Publish(new CdnBenchmarkSnapshot(_optimizer.Time.GetUtcNow(), best?.Host, results, Candidates));
    }

    private void SetCurrent(CdnRoute route, CdnDecision decision, bool refreshRecommended = false)
    {
        lock (_gate)
        {
            SetCurrentLocked(route, decision);
            _refreshRecommended = refreshRecommended;
        }
    }

    private void SetCurrentLocked(CdnRoute route, CdnDecision decision)
    {
        _current = route;
        _decision = decision;
    }

    private static HashSet<string> DisabledHosts(CdnOptions options) =>
        options.DisabledHosts.Select(CdnUrl.NormalizeHost).OfType<string>().ToHashSet(StringComparer.Ordinal);
}
