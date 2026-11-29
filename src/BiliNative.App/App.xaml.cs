using BiliNative.App.Services;
using BiliNative.Download;
using Microsoft.UI.Xaml;

namespace BiliNative.App;

public partial class App : Application
{
    private static readonly string CrashLogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BiliNative", "logs", "crash.log");

    public App()
    {
        InitializeComponent();
        ApplySavedTheme();
        UnhandledException += (_, e) => WriteCrashLog($"{e.Message}\n{e.Exception}");
        DebugSettings.XamlResourceReferenceFailed += (_, e) => WriteCrashLog("XamlResourceReferenceFailed: " + e.Message);
    }

    public static MainWindow? MainWindow { get; private set; }

    /// <summary>The icon the windows show in the taskbar and the window switcher.</summary>
    public static string IconPath { get; } = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");

    /// <summary>Shared API client (one HttpClient, cookie jar and device identity for the whole app).</summary>
    public static BiliNative.Network.BiliClient Bili { get; } = new(
        new BiliNative.Network.BiliClientOptions { Log = static message => AppLog.Write("network", message) },
        new BiliNative.Network.Session.JsonFileDeviceIdentityStore());

    /// <summary>CDN node selection shared by every playback (results persist in %LOCALAPPDATA%\BiliNative\cdn.json).</summary>
    public static BiliNative.Network.Cdn.CdnOptimizer Cdn { get; } = new(
        Bili,
        AppSettings.Current.Cdn.ToOptions(message => AppLog.Write("cdn", message)),
        new BiliNative.Network.Cdn.JsonFileCdnResultStore());

    /// <summary>
    /// Offline cache queue (jobs persist in %LOCALAPPDATA%\BiliNative\downloads.json). The export folder and audio
    /// format are read from the settings whenever a job is created.
    /// </summary>
    public static DownloadManager Downloads { get; } = new(
        Bili,
        Cdn,
        new DownloadManagerOptions
        {
            IndexPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BiliNative", "downloads.json"),
            OutputDirectory = static () => AppSettings.Current.Download.ResolvedDirectory,
            AudioFormat = static () => AppSettings.Current.Download.AudioFormatValue,
            ParallelCount = AppSettings.Current.Download.ParallelCount,
            Log = static message => AppLog.Write("download", message),
        });

    /// <summary>Completes once the persisted download list is loaded; false when <see cref="Downloads"/> is unusable.</summary>
    public static Task<bool> DownloadsReady { get; private set; } = Task.FromResult(false);

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            var window = MainWindow = new MainWindow();
            DownloadsReady = DownloadStores.Live.InitializeAsync();
            DownloadActionHandlers.Register();
            MainWindow.Activate();
            _ = AccountService.InitializeAsync();
            Player.PlayerWindowManager.Initialize();
            _ = Controls.UpdateDialog.PromptAtLaunchAsync(() => window.Content as FrameworkElement, window.SplashDismissed);
        }
        catch (Exception ex)
        {
            WriteCrashLog(ex.ToString());
            throw;
        }
    }

    /// <summary>
    /// Starts the app in the saved theme, so everything outside the window's root element matches it from the first
    /// frame. The app theme can only be set while starting.
    /// </summary>
    private void ApplySavedTheme()
    {
        var theme = AppSettings.Current.ThemeValue;
        if (theme == ElementTheme.Default)
        {
            return;
        }
        try
        {
            RequestedTheme = theme == ElementTheme.Dark ? ApplicationTheme.Dark : ApplicationTheme.Light;
        }
        catch (Exception ex)
        {
            // The window root still applies the saved theme.
            AppLog.Write("theme", $"setting the app theme failed: {ex.Message}");
        }
    }

    private static void WriteCrashLog(string text)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CrashLogPath)!);
            File.AppendAllText(CrashLogPath, $"[{DateTime.Now:O}] {text}\n\n");
        }
        catch (IOException)
        {
        }
    }
}
