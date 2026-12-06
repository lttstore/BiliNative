using BiliNative.App.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace BiliNative.App.Player.Controls;

/// <summary>选集 under the toolbar: the episodes of the collection or the parts of the video, folded away on request.</summary>
public sealed partial class PlayerRightPanel
{
    /// <summary>The list is open; folding it away holds for the videos that follow in the window.</summary>
    private bool _episodesOpen = true;

    private void InitializeEpisodes() => EpisodeCards.EpisodeInvoked += entry => ViewModel?.OpenEpisode(entry);

    private void SyncEpisodes()
    {
        var vm = ViewModel!;
        var list = vm.Episodes;
        EpisodeSection.Visibility = list is null ? Visibility.Collapsed : Visibility.Visible;
        if (list is null)
        {
            EpisodeCards.Show(null, -1);
            return;
        }
        EpisodeTitleText.Text = list.Title;
        EpisodeCountText.Text = vm.EpisodeIndex >= 0
            ? $"（{vm.EpisodeIndex + 1}/{list.Entries.Count}）"
            : $"（共 {list.Entries.Count} 个）";
        EpisodeCards.Show(list, vm.EpisodeIndex);
        SyncEpisodesOpen();
        EpisodeCards.ScrollToCurrent();
    }

    private void SyncEpisodesOpen()
    {
        EpisodeCards.Visibility = _episodesOpen ? Visibility.Visible : Visibility.Collapsed;
        EpisodeToggleText.Text = _episodesOpen ? "收起" : "展开";
        EpisodeToggleRotation.Angle = _episodesOpen ? 180 : 0;
    }

    private void OnEpisodeHeaderTapped(object sender, TappedRoutedEventArgs e)
    {
        _episodesOpen = !_episodesOpen;
        SyncEpisodesOpen();
        if (_episodesOpen)
        {
            EpisodeCards.ScrollToCurrent();
        }
    }

    private void OnEpisodeHeaderPointerEntered(object sender, PointerRoutedEventArgs e) =>
        EpisodeToggleText.Foreground = ThemeBrushes.Get(this, "BrandPinkBrush");

    private void OnEpisodeHeaderPointerExited(object sender, PointerRoutedEventArgs e) =>
        EpisodeToggleText.Foreground = ThemeBrushes.Get(this, "Text2Brush");
}
