using System.Globalization;
using System.Reflection;
using Velopack;
using Velopack.Locators;
using Velopack.Logging;
using Velopack.Sources;

namespace BiliNative.App.Services;

public enum UpdateState
{
    /// <summary>Nothing checked yet in this session.</summary>
    Idle,
    Checking,
    /// <summary>A newer release is published; <see cref="UpdateService.Offer"/> describes it.</summary>
    Available,
    UpToDate,
    Failed,
    /// <summary>Running from a development build rather than an installation, so there is nothing to update.</summary>
    NotInstalled,
}

/// <summary>A newer release found by a check, ready to be downloaded and installed.</summary>
public sealed class UpdateOffer
{
    /// <param name="feed">The releases the check found, for the notes of versions the update skips.</param>
    internal UpdateOffer(UpdateManager manager, UpdateInfo info, SemanticVersion? current, VelopackAsset[] feed)
    {
        Manager = manager;
        Info = info;
        var target = info.TargetFullRelease;
        Version = target.Version.ToString();

        // Each release's notes describe only that release, so an update across several versions lists them all
        var releases = feed
            .Where(a => a.Type == VelopackAssetType.Full && a.Version <= target.Version)
            .GroupBy(a => a.Version)
            .Select(g => g.First())
            .ToList();
        var skipped = releases
            .Where(a => current is null || a.Version > current)
            .OrderByDescending(a => a.Version)
            .Select(a => a.NotesMarkdown)
            .ToList();
        var installed = releases.Where(a => current is not null && a.Version <= current).Select(a => a.NotesMarkdown);
        Notes = skipped.Count > 0 ? ReleaseNotes.Combine(skipped, installed) : ReleaseNotes.Parse(target.NotesMarkdown);

        // Mirrors Velopack's choice between the delta chain and the full package
        var deltas = info.DeltasToTarget;
        var deltaSize = deltas.Sum(d => d.Size);
        UsesDeltas = info.BaseRelease?.FileName is not null && deltas.Length is > 0 and <= MaxDeltas
            && deltaSize <= info.TargetFullRelease.Size;
        DownloadBytes = UsesDeltas ? deltaSize : info.TargetFullRelease.Size;
    }

    /// <summary>Velopack's default for <c>UpdateOptions.MaximumDeltasBeforeFallback</c>.</summary>
    private const int MaxDeltas = 10;

    /// <summary>The channel's manager, which downloads from the feed the release was found in.</summary>
    internal UpdateManager Manager { get; }

    internal UpdateInfo Info { get; }

    public string Version { get; }

    public ReleaseNotes Notes { get; }

    /// <summary>Bytes the download transfers: the delta packages, or the full package.</summary>
    public long DownloadBytes { get; }

    /// <summary>The download is a chain of deltas that Velopack then merges into the full package.</summary>
    public bool UsesDeltas { get; }
}

public enum UpdateStage
{
    Downloading,
    /// <summary>Verifying the download and, for deltas, merging them into the new full package.</summary>
    Preparing,
}

/// <param name="Fraction">Progress through <paramref name="Stage"/>, 0–1.</param>
public readonly record struct UpdateProgress(UpdateStage Stage, double Fraction, long ReceivedBytes);

/// <summary>An installation the previous session started that did not take effect.</summary>
public sealed record InstallFailure(string Version, string? Detail);

/// <summary>
/// Updates from the GitHub releases of the public repository through Velopack. A check only looks for a newer
/// release; downloading and installing happen when the person asks for them. Installing exits the app, and
/// Velopack's Update.exe swaps in the new version and starts it again.
/// <para>
/// Releases come in two channels: <see cref="StableChannel"/>, built from main, and <see cref="PreviewChannel"/>,
/// pre-releases built from the dev branch and numbered so that each sorts between the stable releases around it.
/// With 使用预览版 on, a check takes the newer of the two; off, only stable releases, so a preview installed
/// earlier is followed by the next stable release above it.
/// </para>
/// </summary>
public static class UpdateService
{
    private const string RepositoryUrl = "https://github.com/lttstore/BiliNative";

    /// <summary>The channel vpk packs for Windows by default.</summary>
    private const string StableChannel = "win";

    private const string PreviewChannel = "dev";

    private static readonly FeedRecordingSource Source = new(new GithubSource(RepositoryUrl, null, false));
    private static readonly FeedRecordingSource PreviewSource = new(new GithubSource(RepositoryUrl, null, true));

    // Named explicitly: an installed preview would otherwise look in its own channel.
    private static readonly UpdateManager Manager = new(Source, new UpdateOptions { ExplicitChannel = StableChannel });
    private static readonly UpdateManager PreviewManager = new(PreviewSource, new UpdateOptions { ExplicitChannel = PreviewChannel });
    private static readonly string PendingInstallPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BiliNative", "pending-update.txt");
    private static Task<UpdateOffer?>? _running;

    /// <summary>Raised on a background thread whenever <see cref="State"/> changes.</summary>
    public static event Action? StateChanged;

    public static UpdateState State { get; private set; } = Manager.IsInstalled ? UpdateState.Idle : UpdateState.NotInstalled;

    /// <summary>The newer release found by the last check.</summary>
    public static UpdateOffer? Offer { get; private set; }

    /// <summary>Installed version, or the build's own version when running a development build.</summary>
    public static string CurrentVersion { get; } = Manager.CurrentVersion?.ToString() ?? BuildVersion();

    /// <summary>Velopack's own log, where Update.exe records why an installation failed.</summary>
    public static string VelopackLogPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "velopack",
        $"velopack_{Manager.AppId ?? "BiliNativeApp"}.log");

    /// <summary>Looks for a newer release. Concurrent calls share the run in progress.</summary>
    public static Task<UpdateOffer?> CheckAsync()
    {
        if (State == UpdateState.NotInstalled)
        {
            return Task.FromResult<UpdateOffer?>(null);
        }
        return _running ??= RunCheckAsync();
    }

    /// <summary>
    /// Downloads the offered release. When <paramref name="cancel"/> fires, or the download fails, everything it
    /// wrote is deleted, so the next attempt starts from the beginning.
    /// </summary>
    public static async Task DownloadAsync(UpdateOffer offer, Action<UpdateProgress> progress, CancellationToken cancel)
    {
        // Velopack reports 0–70 while downloading deltas and 70–100 while merging them; a full package is 0–100
        void Report(int percent)
        {
            if (offer.UsesDeltas && percent > 70)
            {
                progress(new UpdateProgress(UpdateStage.Preparing, (percent - 70) / 30.0, offer.DownloadBytes));
                return;
            }
            var fraction = offer.UsesDeltas ? percent / 70.0 : percent / 100.0;
            progress(new UpdateProgress(UpdateStage.Downloading, fraction, (long)(offer.DownloadBytes * fraction)));
        }

        try
        {
            progress(new UpdateProgress(UpdateStage.Downloading, 0, 0));
            await offer.Manager.DownloadUpdatesAsync(offer.Info, Report, cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            progress(new UpdateProgress(UpdateStage.Preparing, 1, offer.DownloadBytes));
            AppLog.Write("update", $"{offer.Version} downloaded");
        }
        catch (Exception ex)
        {
            DiscardDownloads();
            if (ex is OperationCanceledException && cancel.IsCancellationRequested)
            {
                AppLog.Write("update", $"{offer.Version} download canceled");
                throw new OperationCanceledException(cancel);
            }
            AppLog.Write("update", $"{offer.Version} download failed: {ex.Message}");
            throw;
        }
    }

    /// <summary>Exits the app; Velopack installs the downloaded release and starts the new version.</summary>
    public static void InstallAndRestart(UpdateOffer offer)
    {
        // Where Velopack's log ends now, so a failure report reads only what this installation adds
        var logLength = File.Exists(VelopackLogPath) ? new FileInfo(VelopackLogPath).Length : 0;
        Directory.CreateDirectory(Path.GetDirectoryName(PendingInstallPath)!);
        File.WriteAllLines(PendingInstallPath, [offer.Version, logLength.ToString(CultureInfo.InvariantCulture)]);
        AppLog.Write("update", $"installing {offer.Version}");
        offer.Manager.ApplyUpdatesAndRestart(offer.Info.TargetFullRelease);
    }

    /// <summary>
    /// The installation the previous session started, when the app still runs the older version. Reports it once:
    /// the record is cleared by this call.
    /// </summary>
    public static InstallFailure? TakeInstallFailure()
    {
        try
        {
            if (!File.Exists(PendingInstallPath))
            {
                return null;
            }
            var lines = File.ReadAllLines(PendingInstallPath);
            File.Delete(PendingInstallPath);
            var version = lines.ElementAtOrDefault(0)?.Trim() ?? "";
            _ = long.TryParse(lines.ElementAtOrDefault(1), NumberStyles.None, CultureInfo.InvariantCulture, out var logOffset);
            if (Manager.CurrentVersion is not { } current
                || !SemanticVersion.TryParse(version, out var target)
                || current >= target)
            {
                return null;
            }
            AppLog.Write("update", $"installing {version} did not take effect");
            return new InstallFailure(version, LastLoggedError(logOffset));
        }
        catch (Exception ex)
        {
            AppLog.Write("update", "reading the pending installation failed: " + ex.Message);
            return null;
        }
    }

    /// <summary>Deletes downloaded releases newer than this one and any incomplete download.</summary>
    public static void DiscardDownloads()
    {
        try
        {
            var locator = VelopackLocator.Current;
            if (locator.PackagesDir is not { } dir || !Directory.Exists(dir))
            {
                return;
            }
            foreach (var package in locator.GetLocalPackages())
            {
                if (Manager.CurrentVersion is { } current && package.Version > current && package.FileName is { } name)
                {
                    File.Delete(Path.Combine(dir, name));
                }
            }
            foreach (var partial in Directory.EnumerateFiles(dir, "*.partial"))
            {
                File.Delete(partial);
            }
        }
        catch (Exception ex)
        {
            AppLog.Write("update", "discarding downloads failed: " + ex.Message);
        }
    }

    private static async Task<UpdateOffer?> RunCheckAsync()
    {
        try
        {
            Set(UpdateState.Checking);
            var stableCheck = Manager.CheckForUpdatesAsync();
            var previewCheck = AppSettings.Current.UsePreviewUpdates
                ? PreviewManager.CheckForUpdatesAsync()
                : Task.FromResult<UpdateInfo?>(null);
            var stable = await stableCheck.ConfigureAwait(false);
            var preview = await previewCheck.ConfigureAwait(false);
            Offer = preview is not null && (stable is null || preview.TargetFullRelease.Version > stable.TargetFullRelease.Version)
                ? new UpdateOffer(PreviewManager, preview, Manager.CurrentVersion, PreviewSource.LastFeed)
                : stable is not null ? new UpdateOffer(Manager, stable, Manager.CurrentVersion, Source.LastFeed)
                : null;
            Set(Offer is null ? UpdateState.UpToDate : UpdateState.Available);
            return Offer;
        }
        catch (Exception ex)
        {
            AppLog.Write("update", "check failed: " + ex.Message);
            Set(UpdateState.Failed);
            return null;
        }
        finally
        {
            _running = null;
        }
    }

    /// <summary>
    /// The message of the last error line Velopack logged past <paramref name="offset"/>, without its process and
    /// time prefix.
    /// </summary>
    private static string? LastLoggedError(long offset)
    {
        try
        {
            if (!File.Exists(VelopackLogPath))
            {
                return null;
            }
            using var stream = new FileStream(VelopackLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            stream.Seek(offset <= stream.Length ? offset : 0, SeekOrigin.Begin);
            using var reader = new StreamReader(stream);
            string? last = null;
            while (reader.ReadLine() is { } line)
            {
                var marker = line.IndexOf("[error]", StringComparison.OrdinalIgnoreCase);
                if (marker >= 0)
                {
                    last = line[(marker + "[error]".Length)..].Trim();
                }
            }
            return string.IsNullOrEmpty(last) ? null : last;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static void Set(UpdateState state)
    {
        State = state;
        StateChanged?.Invoke();
    }

    private static string BuildVersion()
    {
        var version = typeof(UpdateService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        var metadata = version.IndexOf('+');
        return metadata < 0 ? version : version[..metadata];
    }

    /// <summary>
    /// Passes requests to <paramref name="inner"/> and keeps the feed of the last check, which carries every listed
    /// release's notes while <see cref="UpdateInfo"/> keeps only the target's.
    /// </summary>
    private sealed class FeedRecordingSource(IUpdateSource inner) : IUpdateSource
    {
        public VelopackAsset[] LastFeed { get; private set; } = [];

        public async Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId, string channel,
            Guid? stagingId = null, VelopackAsset? latestLocalRelease = null)
        {
            var feed = await inner.GetReleaseFeed(logger, appId, channel, stagingId, latestLocalRelease).ConfigureAwait(false);
            LastFeed = feed.Assets ?? [];
            return feed;
        }

        public Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset releaseEntry, string localFile,
            Action<int> progress, CancellationToken cancelToken = default)
            => inner.DownloadReleaseEntry(logger, releaseEntry, localFile, progress, cancelToken);
    }
}
