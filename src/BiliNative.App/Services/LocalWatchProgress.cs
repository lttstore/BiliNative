using System.Text.Json;
using System.Text.Json.Serialization;

namespace BiliNative.App.Services;

/// <summary>
/// Where each downloaded part was last watched to, persisted as %LOCALAPPDATA%\BiliNative\local-progress.json, so
/// offline playback goes on from there without an account or a network. Parts are keyed by bvid and cid, which stay
/// the same when the file is exported again or moved. A part watched to the end is forgotten and plays from the
/// beginning next time. Used from the UI thread.
/// </summary>
internal static class LocalWatchProgress
{
    /// <summary>The oldest records are dropped beyond this many parts.</summary>
    private const int MaxCount = 500;

    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BiliNative", "local-progress.json");

    private static Dictionary<string, LocalProgressRecord>? s_records;

    /// <summary>The recorded position of a part, or null when it was never watched or was watched to the end.</summary>
    public static LocalProgressRecord? Get(string bvid, long cid)
        => Records.TryGetValue(Key(bvid, cid), out var record) ? record : null;

    /// <summary>Records <paramref name="positionSeconds"/> for a part; a finished part is forgotten instead.</summary>
    public static void Set(string bvid, long cid, double positionSeconds, double durationSeconds, bool finished)
    {
        var records = Records;
        var key = Key(bvid, cid);
        if (finished)
        {
            if (records.Remove(key))
            {
                Save(records);
            }
            return;
        }

        var position = Math.Max(0, Math.Floor(positionSeconds));
        if (records.TryGetValue(key, out var existing) && existing.PositionSeconds == position)
        {
            return;
        }

        records[key] = new LocalProgressRecord(position, Math.Max(0, durationSeconds), DateTimeOffset.UtcNow);
        if (records.Count > MaxCount)
        {
            foreach (var old in records.OrderBy(pair => pair.Value.UpdatedAt).Take(records.Count - MaxCount).ToList())
            {
                records.Remove(old.Key);
            }
        }
        Save(records);
    }

    private static Dictionary<string, LocalProgressRecord> Records => s_records ??= Load();

    private static string Key(string bvid, long cid) => $"{bvid}/{cid}";

    private static Dictionary<string, LocalProgressRecord> Load()
    {
        try
        {
            using var stream = File.OpenRead(FilePath);
            var loaded = JsonSerializer.Deserialize(stream, LocalWatchProgressJsonContext.Default.DictionaryStringLocalProgressRecord);
            if (loaded is not null)
            {
                return loaded
                    .Where(pair => pair.Value is { PositionSeconds: >= 0, DurationSeconds: >= 0 })
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
        }

        return new Dictionary<string, LocalProgressRecord>(StringComparer.Ordinal);
    }

    /// <summary>Writes the file through a temporary file so a crash never leaves a partial one.</summary>
    private static void Save(Dictionary<string, LocalProgressRecord> records)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temp = FilePath + ".tmp";
            using (var stream = File.Create(temp))
            {
                JsonSerializer.Serialize(stream, records, LocalWatchProgressJsonContext.Default.DictionaryStringLocalProgressRecord);
            }

            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("history", $"saving local progress failed: {ex.Message}");
        }
    }
}

/// <param name="PositionSeconds">Where the part was left, in whole seconds.</param>
/// <param name="DurationSeconds">Length of the part; 0 when it was not known yet.</param>
/// <param name="UpdatedAt">When the position was recorded.</param>
internal sealed record LocalProgressRecord(double PositionSeconds, double DurationSeconds, DateTimeOffset UpdatedAt);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Dictionary<string, LocalProgressRecord>))]
internal sealed partial class LocalWatchProgressJsonContext : JsonSerializerContext;
