using System.Net.NetworkInformation;
using System.Text.Json;
using System.Text.Json.Serialization;
using BiliNative.Network.Playback;

namespace BiliNative.App.Services;

/// <summary>
/// What the automatic quality mode remembers between playbacks, persisted as %LOCALAPPDATA%\BiliNative\quality.json:
/// the throughput measured at the start of recent playbacks per network and CDN host, and the streams this machine
/// could not decode smoothly. A missing or unreadable file starts empty.
/// </summary>
internal sealed class AutoQualityStore
{
    private const int MaximumHistories = 32;
    private static readonly TimeSpan HistoryTtl = TimeSpan.FromDays(30);

    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BiliNative", "quality.json");

    private readonly object _lock = new();
    private readonly object _saveLock = new();
    private Dictionary<string, ThroughputHistory> _throughput = new(StringComparer.Ordinal);
    private List<DeviceStrike> _strikes = [];
    private string _network = string.Empty;
    private int _saveQueued;

    private AutoQualityStore()
    {
        try
        {
            using var stream = File.OpenRead(FilePath);
            if (JsonSerializer.Deserialize(stream, AutoQualityJsonContext.Default.AutoQualityState) is { } state)
            {
                _throughput = new Dictionary<string, ThroughputHistory>(state.Throughput ?? [], StringComparer.Ordinal);
                _strikes = [.. state.Device ?? []];
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
        }

        // Enumerating adapters takes a moment; until it finishes the histories of an unnamed network are used.
        _ = Task.Run(RefreshNetwork);
        NetworkChange.NetworkAddressChanged += (_, _) => _ = Task.Run(RefreshNetwork);
    }

    public static AutoQualityStore Current { get; } = new();

    /// <summary>
    /// Throughput a start on the current network can count on: from the history of <paramref name="host"/>, or of
    /// the host used most recently when that one has none. Null without a recent history.
    /// </summary>
    public double? StartEstimate(string? host)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_lock)
        {
            if (host is not null && AutoQualityMemory.StartEstimate(_throughput.GetValueOrDefault(Key(host)), now) is { } known)
            {
                return known;
            }
            var latest = _throughput.Where(e => e.Key.StartsWith(_network + "|", StringComparison.Ordinal)).Select(e => e.Value).MaxBy(h => h.UpdatedAt);
            return AutoQualityMemory.StartEstimate(latest, now);
        }
    }

    public void RecordStart(string host, double mbps)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_lock)
        {
            _throughput[Key(host)] = AutoQualityMemory.AddStart(_throughput.GetValueOrDefault(Key(host)), mbps, now);
            _throughput = _throughput.Where(e => now - e.Value.UpdatedAt < HistoryTtl)
                .OrderByDescending(e => e.Value.UpdatedAt)
                .Take(MaximumHistories)
                .ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        }
        QueueSave();
    }

    public bool IsAvoided(QualityCandidate candidate)
    {
        lock (_lock)
        {
            return AutoQualityMemory.IsAvoided(_strikes, candidate, DateTimeOffset.UtcNow);
        }
    }

    public void RecordStrike(QualityCandidate candidate)
    {
        lock (_lock)
        {
            _strikes = AutoQualityMemory.AddStrike(_strikes, candidate, DateTimeOffset.UtcNow);
        }
        QueueSave();
    }

    private string Key(string host) => _network + "|" + host;

    /// <summary>Names the network by the adapter carrying the default route and its gateway.</summary>
    private void RefreshNetwork()
    {
        var name = string.Empty;
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }
                var gateway = adapter.GetIPProperties().GatewayAddresses.FirstOrDefault(g => !g.Address.Equals(System.Net.IPAddress.Any));
                if (gateway is not null)
                {
                    name = $"{adapter.Id}/{gateway.Address}";
                    break;
                }
            }
        }
        catch (NetworkInformationException)
        {
        }
        lock (_lock)
        {
            _network = name;
        }
    }

    private void QueueSave()
    {
        if (Interlocked.Exchange(ref _saveQueued, 1) == 0)
        {
            _ = Task.Run(Save);
        }
    }

    private void Save()
    {
        Interlocked.Exchange(ref _saveQueued, 0);
        AutoQualityState state;
        lock (_lock)
        {
            state = new AutoQualityState { Throughput = new Dictionary<string, ThroughputHistory>(_throughput), Device = [.. _strikes] };
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temp = FilePath + ".tmp";
            lock (_saveLock)
            {
                using (var stream = File.Create(temp))
                {
                    JsonSerializer.Serialize(stream, state, AutoQualityJsonContext.Default.AutoQualityState);
                }
                File.Move(temp, FilePath, overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("quality", $"save failed: {ex.Message}");
        }
    }
}

internal sealed class AutoQualityState
{
    public Dictionary<string, ThroughputHistory>? Throughput { get; set; }

    public List<DeviceStrike>? Device { get; set; }
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AutoQualityState))]
internal sealed partial class AutoQualityJsonContext : JsonSerializerContext;
