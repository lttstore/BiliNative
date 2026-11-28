using System.Reflection;
using Velopack;
using Velopack.Sources;

namespace BiliNative.App.Services;

public enum UpdateState
{
    /// <summary>Nothing checked yet in this session.</summary>
    Idle,
    Checking,
    Downloading,
    /// <summary>A newer release is downloaded; it is applied on the next launch, or now by restarting.</summary>
    Ready,
    UpToDate,
    Failed,
    /// <summary>Running from a development build rather than an installation, so there is nothing to update.</summary>
    NotInstalled,
}

/// <summary>
/// Updates from the GitHub releases of the public repository through Velopack. A check downloads the newer release
/// (as a delta where possible); Velopack applies it on the next launch, or <see cref="RestartToApply"/> applies it now.
/// </summary>
public static class UpdateService
{
    private const string RepositoryUrl = "https://github.com/lttstore/BiliNative";

    private static readonly UpdateManager Manager = new(new GithubSource(RepositoryUrl, null, false));
    private static Task? _running;
    private static UpdateInfo? _ready;

    /// <summary>Raised on a background thread whenever <see cref="State"/> or <see cref="Progress"/> changes.</summary>
    public static event Action? StateChanged;

    public static UpdateState State { get; private set; } = Manager.IsInstalled ? UpdateState.Idle : UpdateState.NotInstalled;

    /// <summary>Download progress, 0–100, while <see cref="State"/> is <see cref="UpdateState.Downloading"/>.</summary>
    public static int Progress { get; private set; }

    /// <summary>Version of the release being downloaded or ready to apply.</summary>
    public static string? NewVersion { get; private set; }

    /// <summary>Installed version, or the build's own version when running a development build.</summary>
    public static string CurrentVersion { get; } = Manager.CurrentVersion?.ToString() ?? BuildVersion();

    /// <summary>Checks for a newer release and downloads it. Concurrent calls share the run in progress.</summary>
    public static Task CheckAsync()
    {
        if (State is UpdateState.NotInstalled or UpdateState.Ready)
        {
            return Task.CompletedTask;
        }
        return _running ??= RunAsync();
    }

    /// <summary>Applies the downloaded release and restarts the app.</summary>
    public static void RestartToApply()
    {
        if (_ready is { } info)
        {
            Manager.ApplyUpdatesAndRestart(info.TargetFullRelease);
        }
    }

    private static async Task RunAsync()
    {
        try
        {
            Set(UpdateState.Checking);
            var info = await Manager.CheckForUpdatesAsync().ConfigureAwait(false);
            if (info is null)
            {
                Set(UpdateState.UpToDate);
                return;
            }

            NewVersion = info.TargetFullRelease.Version.ToString();
            Progress = 0;
            Set(UpdateState.Downloading);
            await Manager.DownloadUpdatesAsync(info, progress =>
            {
                Progress = progress;
                StateChanged?.Invoke();
            }).ConfigureAwait(false);
            _ready = info;
            Set(UpdateState.Ready);
            AppLog.Write("update", $"{NewVersion} downloaded");
        }
        catch (Exception ex)
        {
            AppLog.Write("update", "check failed: " + ex.Message);
            Set(UpdateState.Failed);
        }
        finally
        {
            _running = null;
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
}
