using System.Text.Json;
using System.Text.Json.Serialization;

namespace BiliNative.App.Services;

/// <summary>
/// Keywords the user searched, newest first, persisted as %LOCALAPPDATA%\BiliNative\search-history.json.
/// Stored on this device only. Used from the UI thread.
/// </summary>
internal static class SearchHistory
{
    private const int MaxCount = 20;
    private const int MaxKeywordLength = 100;

    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BiliNative", "search-history.json");

    private static List<string>? s_items;

    public static event Action? Changed;

    public static IReadOnlyList<string> Items => s_items ??= Load();

    /// <summary>Moves <paramref name="keyword"/> to the front, adding it when new.</summary>
    public static void Add(string keyword)
    {
        keyword = keyword.Trim();
        if (keyword.Length == 0 || keyword.Length > MaxKeywordLength)
        {
            return;
        }
        var items = s_items ??= Load();
        items.RemoveAll(item => string.Equals(item, keyword, StringComparison.Ordinal));
        items.Insert(0, keyword);
        if (items.Count > MaxCount)
        {
            items.RemoveRange(MaxCount, items.Count - MaxCount);
        }
        Save();
    }

    public static void Remove(string keyword)
    {
        var items = s_items ??= Load();
        if (items.RemoveAll(item => string.Equals(item, keyword, StringComparison.Ordinal)) > 0)
        {
            Save();
        }
    }

    public static void Clear()
    {
        var items = s_items ??= Load();
        if (items.Count > 0)
        {
            items.Clear();
            Save();
        }
    }

    private static List<string> Load()
    {
        try
        {
            using var stream = File.OpenRead(FilePath);
            var loaded = JsonSerializer.Deserialize(stream, SearchHistoryJsonContext.Default.ListString) ?? [];
            return loaded
                .Select(item => item?.Trim() ?? string.Empty)
                .Where(item => item.Length is > 0 and <= MaxKeywordLength)
                .Distinct(StringComparer.Ordinal)
                .Take(MaxCount)
                .ToList();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static void Save()
    {
        Changed?.Invoke();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temp = FilePath + ".tmp";
            using (var stream = File.Create(temp))
            {
                JsonSerializer.Serialize(stream, s_items ?? [], SearchHistoryJsonContext.Default.ListString);
            }
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("search", $"saving the history failed: {ex.Message}");
        }
    }
}

[JsonSerializable(typeof(List<string>))]
internal sealed partial class SearchHistoryJsonContext : JsonSerializerContext;
