using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace BiliNative.App.Player.Controls;

/// <summary>选集 on the control bar: the button and the translucent panel of episodes along the right edge of the video.</summary>
public sealed partial class PlayerControlsOverlay
{
    private const double EpisodePanelWidth = 360;

    /// <summary>Space the panel leaves to the left of it in a narrow video area.</summary>
    private const double EpisodePanelMinGap = 40;

    /// <summary>The panel slides in from this far to the right.</summary>
    private const float EpisodePanelSlide = 40;

    /// <summary>Length of the slide and fade, after which a closed panel leaves the layout.</summary>
    private static readonly TimeSpan EpisodePanelFade = TimeSpan.FromMilliseconds(200);

    private static readonly Brush EpisodeOrderHover =
        new SolidColorBrush(Windows.UI.Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));

    private DispatcherQueueTimer? _episodePanelCollapse;
    private bool _episodePanelOpen;

    /// <summary>The last press on the picture closed the episode panel, so its tap does not pause.</summary>
    private bool _episodePanelDismissTap;

    /// <summary>The episode panel is open over the video.</summary>
    public bool IsEpisodePanelOpen => _episodePanelOpen;

    private void InitializeEpisodes()
    {
        EpisodePanelCards.EpisodeInvoked += entry =>
        {
            CloseEpisodePanel();
            ViewModel?.OpenEpisode(entry);
        };
        Surface.SizeChanged += (_, _) => SizeEpisodePanel();
    }

    private void SyncEpisodes()
    {
        var vm = ViewModel!;
        var list = vm.Episodes;
        EpisodeHost.Visibility = list is not null && !_miniLayout ? Visibility.Visible : Visibility.Collapsed;
        if (list is null)
        {
            CloseEpisodePanel();
            EpisodePanelCards.Show(null, -1);
            return;
        }
        EpisodePanelTitle.Text = list.Title;
        EpisodePanelCount.Text = vm.EpisodeIndex >= 0
            ? $"正在播放第 {vm.EpisodeIndex + 1} 个，共 {list.Entries.Count} 个"
            : $"共 {list.Entries.Count} 个";
        EpisodePanelCards.Show(list, vm.EpisodeIndex, vm.EpisodesReversed);
        SyncEpisodeOrderButton();
        if (_episodePanelOpen)
        {
            EpisodePanelCards.ScrollToCurrent();
        }
    }

    /// <summary>The order of the list changed: it shows its first entry, the last of the collection when reversed.</summary>
    private void SyncEpisodeOrder()
    {
        var vm = ViewModel!;
        if (vm.Episodes is null)
        {
            return;
        }
        EpisodePanelCards.Show(vm.Episodes, vm.EpisodeIndex, vm.EpisodesReversed);
        SyncEpisodeOrderButton();
        EpisodePanelCards.ScrollToStart();
    }

    private void SyncEpisodeOrderButton()
    {
        var reversed = ViewModel!.EpisodesReversed;
        var action = reversed ? "正序" : "倒序";
        EpisodeOrderText.Text = action;
        AutomationProperties.SetName(EpisodeOrderButton, action);
        EpisodeOrderFlip.ScaleY = reversed ? -1 : 1;
    }

    private void OnEpisodeOrderClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { Episodes: not null } vm)
        {
            vm.EpisodesReversed = !vm.EpisodesReversed;
        }
    }

    private void OnEpisodeOrderPointerEntered(object sender, PointerRoutedEventArgs e) =>
        EpisodeOrderButton.Background = EpisodeOrderHover;

    private void OnEpisodeOrderPointerExited(object sender, PointerRoutedEventArgs e) =>
        EpisodeOrderButton.ClearValue(BackgroundProperty);

    private void OnEpisodeButtonClick(object sender, RoutedEventArgs e)
    {
        if (_episodePanelOpen)
        {
            CloseEpisodePanel();
        }
        else
        {
            OpenEpisodePanel();
        }
    }

    private void OpenEpisodePanel()
    {
        if (_episodePanelOpen || ViewModel?.Episodes is null || _miniLayout)
        {
            return;
        }
        _episodePanelOpen = true;
        _episodePanelCollapse?.Stop();
        CloseAllPopups();
        SizeEpisodePanel();
        EpisodePanel.Visibility = Visibility.Visible;
        EpisodePanel.Opacity = 1;
        EpisodePanel.Translation = default;
        EpisodeButton.Foreground = (Brush)Resources["PlayerPrimaryBrush"];
        EpisodePanelCards.ScrollToCurrent();
        UpdateAutoHide();
    }

    /// <summary>Closes the episode panel; false when it was not open.</summary>
    public bool CloseEpisodePanel()
    {
        if (!_episodePanelOpen)
        {
            return false;
        }
        _episodePanelOpen = false;
        EpisodePanel.Opacity = 0;
        EpisodePanel.Translation = new System.Numerics.Vector3(EpisodePanelSlide, 0, 0);
        EpisodeButton.ClearValue(ForegroundProperty);
        if (_episodePanelCollapse is null)
        {
            _episodePanelCollapse = DispatcherQueue.CreateTimer();
            _episodePanelCollapse.IsRepeating = false;
            _episodePanelCollapse.Interval = EpisodePanelFade;
            _episodePanelCollapse.Tick += (_, _) =>
            {
                if (!_episodePanelOpen)
                {
                    EpisodePanel.Visibility = Visibility.Collapsed;
                }
            };
        }
        _episodePanelCollapse.Start();
        UnpinnedPopupClosed();
        return true;
    }

    private void SizeEpisodePanel() =>
        EpisodePanel.Width = Math.Max(0, Math.Min(EpisodePanelWidth, Surface.ActualWidth - EpisodePanelMinGap));

    private void OnEpisodePanelCloseClick(object sender, RoutedEventArgs e) => CloseEpisodePanel();

    // Taps on the panel are its own: they must not reach the picture, where they would pause or go fullscreen.
    private void OnEpisodePanelTapped(object sender, TappedRoutedEventArgs e) => e.Handled = true;

    private void OnEpisodePanelDoubleTapped(object sender, DoubleTappedRoutedEventArgs e) => e.Handled = true;
}
