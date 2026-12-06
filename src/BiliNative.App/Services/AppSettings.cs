using System.Text.Json;
using System.Text.Json.Serialization;
using BiliNative.Download;
using BiliNative.Network.Cdn;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace BiliNative.App.Services;

/// <summary>
/// User preferences persisted as %LOCALAPPDATA%\BiliNative\settings.json. A missing or unreadable file yields defaults.
/// </summary>
internal sealed class AppSettings
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BiliNative", "settings.json");

    private static readonly object SaveLock = new();

    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(500);

    private DispatcherQueueTimer? _saveTimer;
    private bool _savePending;

    /// <summary>Theme picked in the settings or with the sidebar toggle: "light" or "dark"; null follows the system theme.</summary>
    public string? Theme { get; set; }

    /// <summary>Theme of the player window: "light" or "dark"; null follows the main window.</summary>
    public string? PlayerTheme { get; set; }

    /// <summary>Links in video descriptions ask before they open in the browser.</summary>
    public bool ConfirmExternalLinks { get; set; } = true;

    /// <summary>使用预览版: update checks also offer the pre-releases built from the dev branch.</summary>
    public bool UsePreviewUpdates { get; set; }

    /// <summary>Tab the dynamic page opens on: "video" for 视频; null for 综合.</summary>
    public string? DynamicTab { get; set; }

    public CdnSettings Cdn { get; set; } = new();

    public DownloadSettings Download { get; set; } = new();

    public PlaybackSettings Playback { get; set; } = new();

    public SubtitleSettings Subtitles { get; set; } = new();

    public DanmakuSettings Danmaku { get; set; } = new();

    [JsonIgnore]
    public ElementTheme ThemeValue
    {
        get => Theme switch
        {
            "light" => ElementTheme.Light,
            "dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        set => Theme = value switch
        {
            ElementTheme.Light => "light",
            ElementTheme.Dark => "dark",
            _ => null,
        };
    }

    /// <summary>Settings shared by the whole app, loaded on first use.</summary>
    public static AppSettings Current { get; } = Load();

    public static AppSettings Load()
    {
        try
        {
            using var stream = File.OpenRead(FilePath);
            var loaded = JsonSerializer.Deserialize(stream, AppSettingsJsonContext.Default.AppSettings);
            if (loaded is not null)
            {
                loaded.ThemeValue = loaded.ThemeValue;
                loaded.Cdn ??= new CdnSettings();
                loaded.Cdn.Normalize();
                loaded.Download ??= new DownloadSettings();
                loaded.Download.Normalize();
                loaded.Playback ??= new PlaybackSettings();
                loaded.Playback.Normalize();
                loaded.Subtitles ??= new SubtitleSettings();
                loaded.Subtitles.Normalize();
                loaded.Danmaku ??= new DanmakuSettings();
                loaded.Danmaku.Normalize();
                return loaded;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
        }

        return new AppSettings();
    }

    /// <summary>
    /// Saves once changes have stopped for <see cref="SaveDelay"/>: for values a slider changes many times a second.
    /// Called on a UI thread; elsewhere it saves at once. <see cref="Save"/> and <see cref="FlushPendingSave"/>
    /// write a pending save straight away.
    /// </summary>
    public void SaveSoon()
    {
        if (_saveTimer is null)
        {
            if (DispatcherQueue.GetForCurrentThread() is not { } queue)
            {
                Save();
                return;
            }
            _saveTimer = queue.CreateTimer();
            _saveTimer.IsRepeating = false;
            _saveTimer.Interval = SaveDelay;
            _saveTimer.Tick += (_, _) => FlushPendingSave();
        }
        _savePending = true;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>Writes a save <see cref="SaveSoon"/> is still waiting with; nothing when there is none.</summary>
    public void FlushPendingSave()
    {
        if (_savePending)
        {
            Save();
        }
    }

    /// <summary>Writes the file through a temporary file so a crash never leaves a partial settings.json.</summary>
    public void Save()
    {
        _savePending = false;
        _saveTimer?.Stop();
        lock (SaveLock)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var temp = FilePath + ".tmp";
                using (var stream = File.Create(temp))
                {
                    JsonSerializer.Serialize(stream, this, AppSettingsJsonContext.Default.AppSettings);
                }

                File.Move(temp, FilePath, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Write("settings", $"save failed: {ex.Message}");
            }
        }
    }
}

/// <summary>Playback CDN preferences. <see cref="Mode"/> and <see cref="RefreshPolicy"/> are stored as lowercase names.</summary>
internal sealed class CdnSettings
{
    public string Mode { get; set; } = "auto";

    public string? PinnedHost { get; set; }

    public List<string> DisabledHosts { get; set; } = [];

    public List<string> CustomHosts { get; set; } = [];

    public string RefreshPolicy { get; set; } = CdnRefreshPolicy.Balanced.Name;

    [JsonIgnore]
    public CdnMode ModeValue
    {
        get => Mode switch
        {
            "pinned" => CdnMode.Pinned,
            "off" => CdnMode.Off,
            _ => CdnMode.Auto,
        };
        set => Mode = value switch
        {
            CdnMode.Pinned => "pinned",
            CdnMode.Off => "off",
            _ => "auto",
        };
    }

    [JsonIgnore]
    public CdnRefreshPolicy RefreshPolicyValue
    {
        get => RefreshPolicy switch
        {
            "frequent" => CdnRefreshPolicy.Frequent,
            "economy" => CdnRefreshPolicy.Economy,
            _ => CdnRefreshPolicy.Balanced,
        };
        set => RefreshPolicy = value.Name;
    }

    public CdnOptions ToOptions(Action<string>? log) => ApplyTo(new CdnOptions { Log = log });

    /// <summary>Returns <paramref name="options"/> with the user's CDN preferences applied; every other tunable is kept.</summary>
    public CdnOptions ApplyTo(CdnOptions options) => options with
    {
        Mode = ModeValue,
        PinnedHost = PinnedHost,
        DisabledHosts = [.. DisabledHosts],
        CustomHosts = [.. CustomHosts],
        RefreshPolicy = RefreshPolicyValue,
    };

    /// <summary>Drops invalid or duplicate hosts so hand-edited files cannot break host handling.</summary>
    internal void Normalize()
    {
        DisabledHosts = Clean(DisabledHosts, requireRewriteTarget: false);
        CustomHosts = Clean(CustomHosts, requireRewriteTarget: true);
        PinnedHost = CdnUrl.NormalizeHost(PinnedHost);
        ModeValue = ModeValue;
        RefreshPolicyValue = RefreshPolicyValue;
    }

    private static List<string> Clean(List<string>? hosts, bool requireRewriteTarget)
    {
        var result = new List<string>();
        foreach (var value in hosts ?? [])
        {
            var host = CdnUrl.NormalizeHost(value);
            if (host is not null && (!requireRewriteTarget || CdnUrl.IsRewriteTarget(host)) && !result.Contains(host))
            {
                result.Add(host);
            }
        }

        return result;
    }
}

/// <summary>Offline cache preferences. Changes apply to downloads created afterwards.</summary>
internal sealed class DownloadSettings
{
    public const int MaxParallelCount = 3;

    /// <summary>Export folder; null uses <see cref="DefaultDirectory"/>.</summary>
    public string? Directory { get; set; }

    /// <summary>Format of audio-only downloads: "m4a" or "mp3".</summary>
    public string AudioFormat { get; set; } = "m4a";

    /// <summary>Number of downloads transferred at the same time (1–3).</summary>
    public int ParallelCount { get; set; } = 1;

    /// <summary>&lt;Downloads known folder&gt;\BiliNative.</summary>
    public static string DefaultDirectory { get; } = Path.Combine(NativeMethods.GetDownloadsFolder(), "BiliNative");

    [JsonIgnore]
    public string ResolvedDirectory => Directory ?? DefaultDirectory;

    [JsonIgnore]
    public AudioExportFormat AudioFormatValue
    {
        get => AudioFormat == "mp3" ? AudioExportFormat.Mp3 : AudioExportFormat.M4a;
        set => AudioFormat = value == AudioExportFormat.Mp3 ? "mp3" : "m4a";
    }

    /// <summary>Drops relative or blank folders and out-of-range values so hand-edited files cannot break downloads.</summary>
    internal void Normalize()
    {
        var directory = Directory?.Trim();
        Directory = !string.IsNullOrEmpty(directory) && Path.IsPathFullyQualified(directory) ? directory : null;
        AudioFormatValue = string.Equals(AudioFormat?.Trim(), "mp3", StringComparison.OrdinalIgnoreCase)
            ? AudioExportFormat.Mp3
            : AudioExportFormat.M4a;
        ParallelCount = Math.Clamp(ParallelCount, 1, MaxParallelCount);
    }
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class AppSettingsJsonContext : JsonSerializerContext;
