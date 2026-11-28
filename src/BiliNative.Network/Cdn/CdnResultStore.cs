using System.Text.Json;
using System.Text.Json.Serialization;

namespace BiliNative.Network.Cdn;

/// <summary>The automatic choice and when it was measured.</summary>
public sealed record CdnAutoBest
{
    public required string Host { get; init; }

    public DateTimeOffset MeasuredAt { get; init; }

    public CdnBenchmarkStage Stage { get; init; }

    public double Mbps { get; init; }
}

/// <summary>Benchmark and playback history of one host (exponentially smoothed throughput).</summary>
public sealed record CdnHostHealth
{
    public int Successes { get; init; }

    public int Failures { get; init; }

    /// <summary>Stalls reported during real playback.</summary>
    public int PlaybackFailures { get; init; }

    public double? Mbps { get; init; }

    public double? TtfbMs { get; init; }

    public CdnBenchmarkStage? LastStage { get; init; }

    public DateTimeOffset LastSeenAt { get; init; }

    public DateTimeOffset? LastTestedAt { get; init; }

    public DateTimeOffset? LastFailureAt { get; init; }

    /// <summary>
    /// Playback failures (stalls and stream errors) as of <see cref="LastFailureAt"/>, each one fading with
    /// <see cref="CdnOptions.StallPenaltyHalfLife"/>. Null in files written before it existed.
    /// </summary>
    public double? StallScore { get; init; }
}

/// <summary>Everything <see cref="CdnOptimizer"/> persists. Contains host names only, never signed URLs.</summary>
public sealed record CdnStoreState
{
    public const int CurrentSchema = 1;

    public int Schema { get; init; } = CurrentSchema;

    public CdnAutoBest? AutoBest { get; init; }

    public IReadOnlyDictionary<string, CdnHostHealth> Hosts { get; init; } = new Dictionary<string, CdnHostHealth>();
}

/// <summary>Persistence of CDN results.</summary>
public interface ICdnResultStore
{
    /// <summary>Returns the saved state, or null when none exists or it cannot be read.</summary>
    ValueTask<CdnStoreState?> LoadAsync(CancellationToken cancellationToken = default);

    ValueTask SaveAsync(CdnStoreState state, CancellationToken cancellationToken = default);
}

/// <summary>Keeps results for the lifetime of the process.</summary>
public sealed class InMemoryCdnResultStore : ICdnResultStore
{
    private volatile CdnStoreState? _state;

    public InMemoryCdnResultStore(CdnStoreState? initial = null)
    {
        _state = initial;
    }

    public ValueTask<CdnStoreState?> LoadAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(_state);

    public ValueTask SaveAsync(CdnStoreState state, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        _state = state;
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Stores results as JSON, by default at <c>%LOCALAPPDATA%\BiliNative\cdn.json</c>.
/// Writes are atomic (temp file + replace) so a crash never leaves a truncated file behind.
/// </summary>
public sealed class JsonFileCdnResultStore : ICdnResultStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public JsonFileCdnResultStore(string? filePath = null)
    {
        FilePath = filePath ?? DefaultFilePath;
    }

    /// <summary><c>%LOCALAPPDATA%\BiliNative\cdn.json</c>.</summary>
    public static string DefaultFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BiliNative",
        "cdn.json");

    public string FilePath { get; }

    public async ValueTask<CdnStoreState?> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(FilePath))
            {
                return null;
            }

            await using var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
            var state = await JsonSerializer.DeserializeAsync(stream, CdnJsonContext.Default.CdnStoreState, cancellationToken)
                .ConfigureAwait(false);
            return state?.Schema == CdnStoreState.CurrentSchema ? state : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // A corrupt or unreadable file only costs one benchmark; it is overwritten on the next save.
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask SaveAsync(CdnStoreState state, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempPath = FilePath + ".tmp";
            await using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, state, CdnJsonContext.Default.CdnStoreState, cancellationToken)
                    .ConfigureAwait(false);
            }

            File.Move(tempPath, FilePath, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CdnStoreState))]
internal sealed partial class CdnJsonContext : JsonSerializerContext;
