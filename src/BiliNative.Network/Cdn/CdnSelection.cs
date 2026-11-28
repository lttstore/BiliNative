namespace BiliNative.Network.Cdn;

internal enum CdnResultAge
{
    Fresh,
    Stale,
    Expired,
}

/// <summary>Pure selection rules (candidate order, ranking, hysteresis, recovery, cache age, learning).</summary>
internal static class CdnSelection
{
    private const int LegacyStallCap = 4;

    /// <summary>Upper bound of the stall score: with it the penalty of the worst host is gone after about 10 days.</summary>
    private const double MaximumStallScore = 8;

    /// <summary>
    /// Usable results ordered best first: stage 2 before stage 1, then Mbps, TTFB and host. <paramref name="penalties"/>
    /// (see <see cref="StallPenalties"/>) scale the Mbps of hosts that failed playback before.
    /// </summary>
    public static List<CdnBenchmarkResult> Rank(IEnumerable<CdnBenchmarkResult> results, IReadOnlyDictionary<string, double>? penalties = null) =>
        results.Where(IsUsable)
            .OrderByDescending(Confidence)
            .ThenByDescending(r => Effective(r, penalties))
            .ThenBy(r => r.TtfbMs)
            .ThenBy(r => r.Host, StringComparer.Ordinal)
            .ToList();

    public static CdnBenchmarkResult? SelectBest(IEnumerable<CdnBenchmarkResult> results, IReadOnlyDictionary<string, double>? penalties = null) =>
        Rank(results, penalties).FirstOrDefault();

    /// <summary>
    /// Playback failures of a host that still count at <paramref name="now"/>: each one halves every
    /// <paramref name="halfLife"/>. Records without a stored score use their stall count, capped so that an old
    /// habit of stalling fades within weeks.
    /// </summary>
    public static double StallScore(CdnHostHealth health, DateTimeOffset now, TimeSpan halfLife)
    {
        if (halfLife <= TimeSpan.Zero || health.LastFailureAt is not { } failedAt)
        {
            return 0;
        }

        var score = health.StallScore ?? Math.Min(health.PlaybackFailures, LegacyStallCap);
        var age = now - failedAt;
        return age <= TimeSpan.Zero ? score : score * Math.Pow(0.5, age / halfLife);
    }

    /// <summary>
    /// Ranking factors (below 1) of the hosts that failed playback more than once recently: the first failure is
    /// covered by the quarantine alone, every further one halves the host's measured throughput.
    /// </summary>
    public static Dictionary<string, double> StallPenalties(IReadOnlyDictionary<string, CdnHostHealth> health, DateTimeOffset now, TimeSpan halfLife)
    {
        var penalties = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (host, entry) in health)
        {
            var excess = StallScore(entry, now, halfLife) - 1;
            if (excess > 0.05)
            {
                penalties[host] = Math.Pow(0.5, excess);
            }
        }

        return penalties;
    }

    /// <summary>Health after a playback failure (a stall, or a stream that would not open).</summary>
    public static CdnHostHealth ApplyPlaybackFailure(CdnHostHealth? old, bool playbackStall, DateTimeOffset now, TimeSpan halfLife)
    {
        old ??= new CdnHostHealth();
        return old with
        {
            Failures = old.Failures + 1,
            PlaybackFailures = old.PlaybackFailures + (playbackStall ? 1 : 0),
            StallScore = Math.Min(Math.Round(StallScore(old, now, halfLife) + 1, 3), MaximumStallScore),
            LastFailureAt = now,
            LastSeenAt = now,
        };
    }

    /// <summary>
    /// Best result, unless the previous automatic choice is among the results and the best is less than
    /// <paramref name="minimumImprovementRatio"/> faster than it.
    /// </summary>
    public static CdnBenchmarkResult? ChooseAuto(
        IReadOnlyCollection<CdnBenchmarkResult> results, string? currentHost, double minimumImprovementRatio, IReadOnlyDictionary<string, double>? penalties = null)
    {
        var best = SelectBest(results, penalties);
        if (best is null || string.IsNullOrEmpty(currentHost) || best.Host == currentHost)
        {
            return best;
        }

        var current = results.FirstOrDefault(r => r.Host == currentHost && r.Ok && double.IsFinite(r.Mbps) && r.Mbps > 0);
        if (current is null)
        {
            return best;
        }

        return Effective(best, penalties) >= Effective(current, penalties) * (1 + minimumImprovementRatio) ? best : current;
    }

    /// <summary>Best result that is neither the stalled current host nor a recently stalled one.</summary>
    public static CdnBenchmarkResult? SelectRecovery(
        IEnumerable<CdnBenchmarkResult> results, string? currentHost, IEnumerable<string> excludedHosts, IReadOnlyDictionary<string, double>? penalties = null)
    {
        var excluded = new HashSet<string>(excludedHosts, StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(currentHost))
        {
            excluded.Add(currentHost);
        }

        return SelectBest(results.Where(r => !excluded.Contains(r.Host)), penalties);
    }

    /// <summary>Hosts whose last playback failure (stall or stream error) is younger than <paramref name="window"/>.</summary>
    public static HashSet<string> QuarantinedHosts(IReadOnlyDictionary<string, CdnHostHealth> health, DateTimeOffset now, TimeSpan window) =>
        window <= TimeSpan.Zero
            ? new HashSet<string>(StringComparer.Ordinal)
            : health.Where(e => e.Value.LastFailureAt is { } failed && now - failed < window)
                .Select(e => e.Key)
                .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// <paramref name="results"/> without the quarantined hosts, unless none of the others reaches
    /// <paramref name="minimumMbps"/>: a host that failed recently still beats one too slow for the video.
    /// </summary>
    public static IReadOnlyCollection<CdnBenchmarkResult> WithoutQuarantined(
        IReadOnlyCollection<CdnBenchmarkResult> results, IReadOnlySet<string> quarantined, double minimumMbps = 0)
    {
        if (quarantined.Count == 0)
        {
            return results;
        }

        var kept = results.Where(r => !quarantined.Contains(r.Host)).ToList();
        return kept.Any(r => IsUsable(r) && r.Mbps >= minimumMbps) ? kept : results;
    }

    /// <summary>Stage 1 winners that enter stage 2: by Mbps, then TTFB.</summary>
    public static List<CdnBenchmarkResult> Finalists(IEnumerable<CdnBenchmarkResult> quickResults, int count) =>
        quickResults.Where(r => r.Ok && double.IsFinite(r.Mbps) && r.Mbps > 0)
            .OrderByDescending(r => r.Mbps)
            .ThenBy(r => r.TtfbMs)
            .Take(Math.Max(count, 0))
            .ToList();

    /// <summary>
    /// Benchmark window: eligible candidates with the preferred host first, then by source priority, keeping
    /// discovery order inside a source.
    /// </summary>
    public static List<CdnCandidate> ChooseBenchmarkCandidates(IEnumerable<CdnCandidate> candidates, string? preferredHost, int limit) =>
        limit <= 0
            ? []
            : candidates.Where(c => c.IsEligible)
                .Select((candidate, index) => (candidate, index, priority: candidate.Host == preferredHost ? -1 : (int)candidate.Source))
                .OrderBy(x => x.priority)
                .ThenBy(x => x.index)
                .Take(limit)
                .Select(x => x.candidate)
                .ToList();

    /// <summary>Most recent stalled hosts, deduplicated, oldest first, at most <paramref name="limit"/>.</summary>
    public static List<string> RetainRecentStalledHosts(IEnumerable<string> hosts, int limit)
    {
        if (limit <= 0)
        {
            return [];
        }

        var recent = new List<string>();
        foreach (var host in hosts)
        {
            if (string.IsNullOrEmpty(host))
            {
                continue;
            }

            recent.Remove(host);
            recent.Add(host);
        }

        return recent.Count > limit ? recent.GetRange(recent.Count - limit, limit) : recent;
    }

    public static CdnResultAge ClassifyAge(DateTimeOffset measuredAt, DateTimeOffset now, CdnRefreshPolicy policy)
    {
        if (measuredAt == default || policy.SoftTtl <= TimeSpan.Zero || policy.HardTtl <= policy.SoftTtl)
        {
            return CdnResultAge.Expired;
        }

        var age = now - measuredAt;
        if (age < TimeSpan.Zero)
        {
            age = TimeSpan.Zero;
        }

        return age < policy.SoftTtl ? CdnResultAge.Fresh : age < policy.HardTtl ? CdnResultAge.Stale : CdnResultAge.Expired;
    }

    /// <summary>Learned candidates: hosts with a success or fewer than 3 failures, by success ratio, Mbps, recency.</summary>
    public static List<string> LearnedHosts(IReadOnlyDictionary<string, CdnHostHealth> health) =>
        health.Where(e => CdnUrl.IsRewriteTarget(e.Key) && (e.Value.Successes > 0 || e.Value.Failures < 3))
            .OrderByDescending(e => SuccessRatio(e.Value))
            .ThenByDescending(e => e.Value.Mbps ?? 0)
            .ThenByDescending(e => e.Value.LastSeenAt)
            .Select(e => e.Key)
            .ToList();

    /// <summary>Drops expired entries and keeps at most <paramref name="max"/> hosts, healthy and recent first.</summary>
    public static Dictionary<string, CdnHostHealth> SanitizeHealth(IEnumerable<KeyValuePair<string, CdnHostHealth>> health, DateTimeOffset now, TimeSpan ttl, int max) =>
        health.Where(e => CdnUrl.NormalizeHost(e.Key) == e.Key && now - e.Value.LastSeenAt < ttl)
            .OrderByDescending(e => e.Value.Successes > 0)
            .ThenByDescending(e => e.Value.LastSeenAt)
            .Take(Math.Max(max, 0))
            .ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);

    /// <summary>Folds benchmark results into host health (60/40 exponential smoothing).</summary>
    public static CdnHostHealth ApplyResult(CdnHostHealth? old, CdnBenchmarkResult result, DateTimeOffset now)
    {
        old ??= new CdnHostHealth();
        var next = old with { LastSeenAt = now, LastTestedAt = now };
        if (!result.Ok)
        {
            return next with { Failures = old.Failures + 1 };
        }

        return next with
        {
            Successes = old.Successes + 1,
            Mbps = Math.Round(old.Mbps is { } m ? m * 0.6 + result.Mbps * 0.4 : result.Mbps, 2),
            TtfbMs = Math.Round(old.TtfbMs is { } t ? t * 0.6 + result.TtfbMs * 0.4 : result.TtfbMs),
            LastStage = result.Stage,
        };
    }

    private static double Effective(CdnBenchmarkResult result, IReadOnlyDictionary<string, double>? penalties) =>
        penalties is not null && penalties.TryGetValue(result.Host, out var factor) ? result.Mbps * factor : result.Mbps;

    private static int Confidence(CdnBenchmarkResult result) => result.Stage == CdnBenchmarkStage.Quick ? 1 : 2;

    private static bool IsUsable(CdnBenchmarkResult result) =>
        result.Ok && double.IsFinite(result.Mbps) && result.Mbps > 0 && double.IsFinite(result.TtfbMs);

    private static double SuccessRatio(CdnHostHealth health) =>
        (double)health.Successes / Math.Max(health.Successes + health.Failures, 1);
}
