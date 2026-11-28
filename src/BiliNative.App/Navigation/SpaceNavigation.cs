using BiliNative.App.Pages;
using Microsoft.UI.Windowing;

namespace BiliNative.App.Navigation;

/// <summary>
/// Opens a user's space page from any window of the app: in the player window when it is the one in front, so
/// that going back returns to the video, and in the main window otherwise.
/// </summary>
public static class SpaceNavigation
{
    /// <summary>
    /// Shows the space of the user <paramref name="mid"/>. In the main window, the window comes to the front
    /// (restored when minimized). The space already shown is not opened a second time.
    /// </summary>
    public static void Open(long mid)
    {
        if (mid <= 0 || App.MainWindow is not { } main)
        {
            return;
        }
        if (!main.DispatcherQueue.HasThreadAccess)
        {
            main.DispatcherQueue.TryEnqueue(() => Open(mid));
            return;
        }

        if (Player.PlayerWindowManager.Window is { } player && player.TryOpenSpace(mid))
        {
            return;
        }

        if (main.Frame.Content is not SpacePage { Mid: var shown } || shown != mid)
        {
            main.Navigate(AppRoutes.Space, new NavigationArgs(mid));
        }

        if (main.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
        {
            presenter.Restore();
        }
        main.AppWindow.Show();
        main.Activate();
    }
}
