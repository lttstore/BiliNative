using BiliNative.Network.Models;

namespace BiliNative.Network.Cdn;

/// <summary>
/// Chooses the CDN host stream URLs are played from. Create one instance per app and share it: it caches the
/// automatic choice and per-host health in an <see cref="ICdnResultStore"/>.
/// </summary>
/// <remarks>
/// Startup latency: <see cref="PrepareAsync(DashStream, DashStream?, PlayUrlInfo?, CancellationToken)"/> makes no
/// request when a cached result is younger than the refresh policy's hard TTL. Only a cold start (no usable cached
/// host) probes, in parallel and for at most <see cref="CdnOptions.StartupProbeBudget"/>; the full two-stage
/// benchmark runs later through <see cref="CdnPlaybackSession.RefreshAsync"/>.
/// </remarks>
public sealed class CdnOptimizer
{
    private readonly HttpClient _http;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private Dictionary<string, CdnHostHealth> _health = new(StringComparer.Ordinal);
    private CdnAutoBest? _autoBest;
    private volatile bool _loaded;
    private volatile CdnOptions _options;
    private volatile CdnBenchmarkSnapshot? _lastBenchmark;
    private int _persistQueued;

    /// <param name="http">Client used for probes; reuse <see cref="BiliClient.Http"/>.</param>
    /// <param name="options">Tunables; defaults when null.</param>
    /// <param name="store">Result persistence; defaults to <see cref="JsonFileCdnResultStore"/>.</param>
    /// <param name="timeProvider">Clock for TTLs and timings.</param>
    public CdnOptimizer(HttpClient http, CdnOptions? options = null, ICdnResultStore? store = null, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        _http = http;
        _options = options ?? new CdnOptions();
        Store = store ?? new JsonFileCdnResultStore();
        Time = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Uses the client's HttpClient, user agent and clock.</summary>
    public CdnOptimizer(BiliClient client, CdnOptions? options = null, ICdnResultStore? store = null)
        : this(
            (client ?? throw new ArgumentNullException(nameof(client))).Http,
            WithUserAgent(options ?? new CdnOptions(), client.Options.UserAgent),
            store,
            client.Options.TimeProvider)
    {
    }

    /// <summary>Current tunables. Assign a modified copy to change mode, pinned host or candidates at run time.</summary>
    public CdnOptions Options
    {
        get => _options;
        set => _options = value ?? throw new ArgumentNullException(nameof(value));
    }

    public ICdnResultStore Store { get; }

    /// <summary>Latest results of any session (cold-start probe or full benchmark), for a manual host picker.</summary>
    public CdnBenchmarkSnapshot? LastBenchmark => _lastBenchmark;

    /// <summary>Raised after a cold-start probe settles or a full benchmark completes. May fire on a pool thread.</summary>
    public event EventHandler<CdnBenchmarkSnapshot>? BenchmarkCompleted;

    /// <summary>Headers the player must send with every stream request (same as the probes).</summary>
    public IReadOnlyDictionary<string, string> PlayerHeaders
    {
        get
        {
            var options = _options;
            var userAgent = options.UserAgent ?? _http.DefaultRequestHeaders.UserAgent.ToString();
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["User-Agent"] = userAgent,
                ["Referer"] = options.Referer,
            };
        }
    }

    internal TimeProvider Time { get; }

    internal HttpClient Http => _http;

    /// <summary>Ranking factors of the hosts that failed playback more than once recently.</summary>
    internal Dictionary<string, double> StallPenalties() =>
        CdnSelection.StallPenalties(HealthSnapshot(), Time.GetUtcNow(), _options.StallPenaltyHalfLife);

    /// <summary>Prepares playback of the server's default quality (first video of that quality, best audio).</summary>
    /// <exception cref="ArgumentException">The response has no DASH video.</exception>
    public Task<CdnPlaybackSession> PrepareAsync(PlayUrlInfo playUrl, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(playUrl);
        var video = playUrl.Videos.FirstOrDefault(v => v.Id == playUrl.Quality) ?? playUrl.Videos.FirstOrDefault()
            ?? throw new ArgumentException("The play URL has no DASH video stream.", nameof(playUrl));
        var audio = playUrl.Audios.Count == 0 ? null : playUrl.Audios.MaxBy(a => a.Bandwidth);
        return PrepareAsync(video, audio, playUrl, cancellationToken);
    }

    /// <summary>
    /// Chooses the route for the selected streams. The returned session holds the URLs to play, the ordered
    /// fallback routes and the stall-recovery state; dispose it when playback ends.
    /// </summary>
    /// <param name="video">Video track that will be played (it is also the benchmark sample).</param>
    /// <param name="audio">Audio track, routed to the same host when possible.</param>
    /// <param name="playUrl">Whole response, so every issued host becomes a candidate.</param>
    /// <param name="keepHost">
    /// Host the playback is already on, when only its streams change (a quality switch): in automatic mode it is
    /// kept without probing, as long as it can serve the new streams.
    /// </param>
    public async Task<CdnPlaybackSession> PrepareAsync(
        DashStream video, DashStream? audio, PlayUrlInfo? playUrl = null, CancellationToken cancellationToken = default, string? keepHost = null)
    {
        ArgumentNullException.ThrowIfNull(video);
        var started = Time.GetTimestamp();
        var options = _options;
        if (options.Mode == CdnMode.Auto)
        {
            await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        }

        var session = new CdnPlaybackSession(this, CreateProber(options), video, audio, playUrl);
        try
        {
            await session.InitializeAsync(options, keepHost, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            session.Dispose();
            throw;
        }

        session.PrepareElapsed = Time.GetElapsedTime(started);
        options.Log?.Invoke($"cdn: {session.Decision} -> {session.Current.Host} in {session.PrepareElapsed.TotalMilliseconds:F0} ms");
        return session;
    }

    /// <summary>The cached automatic choice, if any.</summary>
    public async ValueTask<CdnAutoBest?> GetAutoBestAsync(CancellationToken cancellationToken = default)
    {
        await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        lock (_lock)
        {
            return _autoBest;
        }
    }

    /// <summary>Persisted per-host history.</summary>
    public async ValueTask<IReadOnlyDictionary<string, CdnHostHealth>> GetHostHealthAsync(CancellationToken cancellationToken = default)
    {
        await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        lock (_lock)
        {
            return new Dictionary<string, CdnHostHealth>(_health, StringComparer.Ordinal);
        }
    }

    /// <summary>Forgets the automatic choice so the next playback probes again.</summary>
    public async ValueTask ForgetAutoBestAsync(CancellationToken cancellationToken = default)
    {
        await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        lock (_lock)
        {
            _autoBest = null;
        }

        await FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes pending state to the store now (call on shutdown).</summary>
    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        if (!_loaded)
        {
            return;
        }

        await _saveGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Interlocked.Exchange(ref _persistQueued, 0);
            await Store.SaveAsync(Snapshot(), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _saveGate.Release();
        }
    }

    internal CdnProber CreateProber(CdnOptions options) => new(_http, Time, options.UserAgent, options.Referer);

    internal CdnAutoBest? AutoBest
    {
        get
        {
            lock (_lock)
            {
                return _autoBest;
            }
        }
    }

    internal IReadOnlyDictionary<string, CdnHostHealth> HealthSnapshot()
    {
        lock (_lock)
        {
            return new Dictionary<string, CdnHostHealth>(_health, StringComparer.Ordinal);
        }
    }

    internal void RememberHosts(IEnumerable<string> hosts)
    {
        var now = Time.GetUtcNow();
        lock (_lock)
        {
            foreach (var host in hosts)
            {
                _health[host] = (_health.GetValueOrDefault(host) ?? new CdnHostHealth()) with { LastSeenAt = now };
            }

            SanitizeLocked(now);
        }

        SchedulePersist();
    }

    internal void RecordBenchmark(IReadOnlyCollection<CdnBenchmarkResult> results)
    {
        if (results.Count == 0)
        {
            return;
        }

        var now = Time.GetUtcNow();
        lock (_lock)
        {
            foreach (var result in results)
            {
                _health[result.Host] = CdnSelection.ApplyResult(_health.GetValueOrDefault(result.Host), result, now);
            }

            SanitizeLocked(now);
        }

        SchedulePersist();
    }

    /// <summary>Counts a hard failure (URL did not open) or a playback stall against a host.</summary>
    internal void RecordFailure(string host, bool playbackStall)
    {
        var now = Time.GetUtcNow();
        lock (_lock)
        {
            _health[host] = CdnSelection.ApplyPlaybackFailure(_health.GetValueOrDefault(host), playbackStall, now, _options.StallPenaltyHalfLife);
            if (_autoBest?.Host == host)
            {
                _autoBest = null;
            }

            SanitizeLocked(now);
        }

        SchedulePersist();
    }

    internal void SetAutoBest(CdnBenchmarkResult result)
    {
        lock (_lock)
        {
            _autoBest = new CdnAutoBest { Host = result.Host, MeasuredAt = Time.GetUtcNow(), Stage = result.Stage, Mbps = result.Mbps };
        }

        SchedulePersist();
    }

    internal void Publish(CdnBenchmarkSnapshot snapshot)
    {
        _lastBenchmark = snapshot;
        BenchmarkCompleted?.Invoke(this, snapshot);
    }

    private static CdnOptions WithUserAgent(CdnOptions options, string userAgent) =>
        options.UserAgent is null ? options with { UserAgent = userAgent } : options;

    private async ValueTask EnsureLoadedAsync(CancellationToken cancellationToken)
    {
        if (_loaded)
        {
            return;
        }

        await _loadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_loaded)
            {
                return;
            }

            CdnStoreState? state = null;
            try
            {
                state = await Store.LoadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _options.Log?.Invoke($"cdn: result store unreadable ({ex.GetType().Name}); starting empty");
            }

            lock (_lock)
            {
                _autoBest = state?.AutoBest is { } best && CdnUrl.NormalizeHost(best.Host) == best.Host ? best : null;
                _health = new Dictionary<string, CdnHostHealth>(state?.Hosts ?? new Dictionary<string, CdnHostHealth>(), StringComparer.Ordinal);
                SanitizeLocked(Time.GetUtcNow());
            }

            _loaded = true;
        }
        finally
        {
            _loadGate.Release();
        }
    }

    private void SanitizeLocked(DateTimeOffset now)
    {
        var options = _options;
        _health = CdnSelection.SanitizeHealth(_health, now, options.HostHealthTtl, options.MaxLearnedHosts);
    }

    private CdnStoreState Snapshot()
    {
        lock (_lock)
        {
            return new CdnStoreState
            {
                AutoBest = _autoBest,
                Hosts = new Dictionary<string, CdnHostHealth>(_health, StringComparer.Ordinal),
            };
        }
    }

    private void SchedulePersist()
    {
        if (Interlocked.Exchange(ref _persistQueued, 1) == 0)
        {
            _ = Task.Run(PersistAsync);
        }
    }

    private async Task PersistAsync()
    {
        await _saveGate.WaitAsync().ConfigureAwait(false);
        try
        {
            // Reset before taking the snapshot: a later change queues another write instead of being lost.
            Interlocked.Exchange(ref _persistQueued, 0);
            await Store.SaveAsync(Snapshot()).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _options.Log?.Invoke($"cdn: saving results failed ({ex.GetType().Name}: {ex.Message})");
        }
        finally
        {
            _saveGate.Release();
        }
    }
}
