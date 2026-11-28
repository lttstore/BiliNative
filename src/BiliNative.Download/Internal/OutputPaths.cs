using System.Globalization;
using System.Text;

namespace BiliNative.Download.Internal;

/// <summary>Export file names: sanitized, length-capped and made unique.</summary>
internal static class OutputPaths
{
    /// <summary>Full paths are kept below this length (MAX_PATH is 260).</summary>
    private const int PathBudget = 240;
    private const int MaxFolderName = 80;
    private const int MaxFileName = 120;
    private const int MinNameLength = 16;

    /// <summary>Room left for a uniqueness suffix such as <c> (12)</c>.</summary>
    private const int SuffixReserve = 5;

    private static readonly HashSet<char> InvalidChars = [.. Path.GetInvalidFileNameChars()];

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };

    /// <summary>
    /// Desired export path of a job: <c>&lt;dir&gt;\&lt;title&gt;.ext</c> for a single part,
    /// <c>&lt;dir&gt;\&lt;title&gt;\P&lt;page&gt; &lt;part title&gt;.ext</c> for a multi-part video.
    /// </summary>
    public static string Build(string outputDirectory, DownloadRequest request, string extension)
    {
        var directory = Path.GetFullPath(outputDirectory);
        var fallback = request.Bvid;
        if (request.PartCount > 1)
        {
            var folderBudget = Math.Clamp(PathBudget - directory.Length - 1 - MinNameLength - extension.Length - SuffixReserve - 1, MinNameLength, MaxFolderName);
            directory = Path.Combine(directory, Sanitize(request.Title, folderBudget, fallback));
            var partTitle = string.IsNullOrWhiteSpace(request.PartTitle) ? request.Title : request.PartTitle;
            var name = $"P{request.Page.ToString(CultureInfo.InvariantCulture)} {partTitle}";
            return Path.Combine(directory, Sanitize(name, NameBudget(directory, extension), fallback) + extension);
        }

        return Path.Combine(directory, Sanitize(request.Title, NameBudget(directory, extension), fallback) + extension);
    }

    /// <summary>
    /// Moves <paramref name="source"/> to <paramref name="desired"/>, appending <c> (2)</c>, <c> (3)</c>… when the
    /// name is taken. Returns the final path.
    /// </summary>
    public static string MoveToUnique(string source, string desired)
    {
        var directory = Path.GetDirectoryName(desired)!;
        Directory.CreateDirectory(directory);
        var stem = Path.GetFileNameWithoutExtension(desired);
        var extension = Path.GetExtension(desired);
        for (var n = 1; ; n++)
        {
            var candidate = n == 1 ? desired : Path.Combine(directory, $"{stem} ({n.ToString(CultureInfo.InvariantCulture)}){extension}");
            if (File.Exists(candidate) || Directory.Exists(candidate))
            {
                continue;
            }

            try
            {
                File.Move(source, candidate, overwrite: false);
                return candidate;
            }
            catch (IOException) when (File.Exists(candidate) && n < 10_000)
            {
                // Created concurrently by someone else: try the next suffix.
            }
        }
    }

    /// <summary>Turns a title into a valid Windows file name of at most <paramref name="maxLength"/> UTF-16 units.</summary>
    public static string Sanitize(string? value, int maxLength, string fallback)
    {
        var builder = new StringBuilder(value?.Length ?? 0);
        foreach (var c in value ?? string.Empty)
        {
            builder.Append(char.IsControl(c) || InvalidChars.Contains(c) ? '_' : c);
        }

        var name = Truncate(builder.ToString().Trim(), maxLength).Trim().TrimEnd('.', ' ');
        if (name.Length == 0)
        {
            name = Truncate(fallback, maxLength);
        }

        var stem = name.Split('.')[0].TrimEnd(' ');
        return ReservedNames.Contains(stem) ? "_" + name : name;
    }

    private static int NameBudget(string directory, string extension) =>
        Math.Clamp(PathBudget - directory.Length - 1 - extension.Length - SuffixReserve, MinNameLength, MaxFileName);

    private static string Truncate(string value, int maxLength)
    {
        if (value.Length <= maxLength)
        {
            return value;
        }

        var length = maxLength;
        if (char.IsHighSurrogate(value[length - 1]))
        {
            length--;
        }

        return value[..length];
    }
}
