using BiliNative.App.Services;

namespace BiliNative.App.Player;

/// <summary>Owns the single persistent player window (created hidden at startup, reused for every video).</summary>
public static class PlayerWindowManager
{
    private static PlayerWindow? s_window;
    private static PlayerViewModel? s_viewModel;

    /// <summary>Data source for the panel and the offline cache dialog; replaceable before or after <see cref="Initialize"/>.</summary>
    public static IPlayerDetailSource DetailSource
    {
        get;
        set
        {
            field = value;
            if (s_viewModel is not null)
            {
                s_viewModel.Source = value;
            }
        }
    } = new LivePlayerDetailSource(App.Bili);

    /// <summary>The player window, once created.</summary>
    public static PlayerWindow? Window => s_window;

    /// <summary>Creates the hidden player window. Called once from App.OnLaunched.</summary>
    public static void Initialize()
    {
        if (s_window is not null)
        {
            return;
        }
        s_viewModel = new PlayerViewModel(DetailSource);
        s_window = new PlayerWindow(s_viewModel);

        // The hidden player window must not keep the process alive once the main window is gone.
        if (App.MainWindow is { } main)
        {
            main.Closed += (_, _) => Shutdown();
        }
    }

    /// <summary>Shows the player window and loads <paramref name="request"/>.</summary>
    public static void Open(PlayerLaunchRequest request)
    {
        Initialize();
        s_viewModel!.Open(request);
        s_window!.ShowAndActivate();
    }

    private static void Shutdown()
    {
        var window = s_window;
        s_window = null;
        s_viewModel = null;

        // Stopping playback and saving state can take a second or two; both windows leave the screen first.
        App.MainWindow?.AppWindow.Hide();
        window?.AppWindow.Hide();
        window?.CloseForReal();

        // A slider dragged just before closing may still have its settings save waiting.
        AppSettings.Current.FlushPendingSave();

        // Measured node results are saved in the background; write the latest state before the process exits.
        try
        {
            App.Cdn.FlushAsync().Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }

        // Stops the transfers (their progress is kept for the next launch) and writes the job list.
        try
        {
            App.Downloads.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Write("download", $"shutdown failed: {ex.Message}");
        }
    }
}
