using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace BiliNative.Subtitles.Cache;

/// <summary>
/// Disk cache of recognised and translated subtitle blocks: <c>{root}\{media}\{setup hash}-{block}.json</c> for cues and
/// <c>…-{block}.{translation hash}.json</c> for their translations. The setup hash covers service, address, model,
/// language and block layout, so a change of any of them never reuses old results. When the files exceed the size
/// limit, the least recently used are deleted. Thread-safe.
/// </summary>
public sealed class SubtitleCache
{
    private const int FormatVersion = 1;

    private readonly Lock _lock = new();
    private readonly JsonWriterOptions _writerOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public SubtitleCache(string root, long maxBytes)
    {
        Root = root;
        MaxBytes = maxBytes;
    }

    public string Root { get; }

    /// <summary>Size limit; 0 or less disables writing.</summary>
    public long MaxBytes { get; set; }

    /// <summary>Folder for short-lived files of clip preparation; not counted and emptied by <see cref="Clear"/>.</summary>
    public string WorkDirectory => Path.Combine(Root, "tmp");

    public IReadOnlyList<SubtitleCue>? ReadCues(string media, string setupKey, int block)
    {
        var path = CuePath(media, setupKey, block);
        var root = ReadRoot(path);
        if (root is not { } element || !element.TryGetProperty("cues", out var cues) || cues.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var result = new List<SubtitleCue>();
        foreach (var cue in cues.EnumerateArray())
        {
            if (cue.TryGetProperty("s", out var s) && cue.TryGetProperty("e", out var e) && cue.TryGetProperty("t", out var t) &&
                s.ValueKind == JsonValueKind.Number && e.ValueKind == JsonValueKind.Number && t.ValueKind == JsonValueKind.String)
            {
                result.Add(new SubtitleCue(s.GetDouble(), e.GetDouble(), t.GetString()!));
            }
        }

        return result;
    }

    public void WriteCues(string media, string setupKey, int block, IReadOnlyList<SubtitleCue> cues) =>
        Write(CuePath(media, setupKey, block), w =>
        {
            w.WriteStartArray("cues");
            foreach (var cue in cues)
            {
                w.WriteStartObject();
                w.WriteNumber("s", Math.Round(cue.Start, 3));
                w.WriteNumber("e", Math.Round(cue.End, 3));
                w.WriteString("t", cue.Text);
                w.WriteEndObject();
            }

            w.WriteEndArray();
        });

    public IReadOnlyList<string>? ReadTranslations(string media, string setupKey, int block, string translationKey)
    {
        var root = ReadRoot(TranslationPath(media, setupKey, block, translationKey));
        if (root is not { } element || !element.TryGetProperty("lines", out var lines) || lines.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        return [.. lines.EnumerateArray().Select(l => l.ValueKind == JsonValueKind.String ? l.GetString() ?? string.Empty : string.Empty)];
    }

    public void WriteTranslations(string media, string setupKey, int block, string translationKey, IReadOnlyList<string> lines) =>
        Write(TranslationPath(media, setupKey, block, translationKey), w =>
        {
            w.WriteStartArray("lines");
            foreach (var line in lines)
            {
                w.WriteStringValue(line);
            }

            w.WriteEndArray();
        });

    /// <summary>Bytes used by cached subtitles.</summary>
    public long GetSize()
    {
        lock (_lock)
        {
            return Files().Sum(f => f.Length);
        }
    }

    /// <summary>Deletes every cached file.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            if (!Directory.Exists(Root))
            {
                return;
            }

            foreach (var directory in new DirectoryInfo(Root).EnumerateDirectories())
            {
                try
                {
                    directory.Delete(recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }

    /// <summary>A short stable hash of <paramref name="key"/>, used in file names.</summary>
    public static string Hash(string key) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];

    private string MediaDirectory(string media)
    {
        var safe = new string([.. media.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_')]);
        return Path.Combine(Root, safe);
    }

    private string CuePath(string media, string setupKey, int block) =>
        Path.Combine(MediaDirectory(media), $"{Hash(setupKey)}-{block.ToString(CultureInfo.InvariantCulture)}.json");

    private string TranslationPath(string media, string setupKey, int block, string translationKey) =>
        Path.Combine(MediaDirectory(media), $"{Hash(setupKey)}-{block.ToString(CultureInfo.InvariantCulture)}.{Hash(translationKey)}.json");

    private JsonElement? ReadRoot(string path)
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return null;
                }

                var bytes = File.ReadAllBytes(path);
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
                using var document = JsonDocument.Parse(bytes);
                var root = document.RootElement;
                return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("v", out var v) && v.ValueKind == JsonValueKind.Number &&
                    v.GetInt32() == FormatVersion
                    ? root.Clone()
                    : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return null;
            }
        }
    }

    private void Write(string path, Action<Utf8JsonWriter> body)
    {
        lock (_lock)
        {
            if (MaxBytes <= 0)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temporary = path + ".tmp";
                using (var stream = File.Create(temporary))
                using (var writer = new Utf8JsonWriter(stream, _writerOptions))
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("v", FormatVersion);
                    body(writer);
                    writer.WriteEndObject();
                }

                File.Move(temporary, path, overwrite: true);
                Trim();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>Deletes the least recently used files until the cache fits <see cref="MaxBytes"/>.</summary>
    private void Trim()
    {
        var files = Files().ToList();
        var total = files.Sum(f => f.Length);
        if (total <= MaxBytes)
        {
            return;
        }

        foreach (var file in files.OrderBy(f => f.LastWriteTimeUtc))
        {
            try
            {
                var length = file.Length;
                file.Delete();
                total -= length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            if (total <= MaxBytes)
            {
                break;
            }
        }
    }

    private IEnumerable<FileInfo> Files()
    {
        if (!Directory.Exists(Root))
        {
            return [];
        }

        return new DirectoryInfo(Root).EnumerateDirectories()
            .Where(d => !string.Equals(d.Name, "tmp", StringComparison.OrdinalIgnoreCase))
            .SelectMany(d => d.EnumerateFiles("*.json"));
    }
}
