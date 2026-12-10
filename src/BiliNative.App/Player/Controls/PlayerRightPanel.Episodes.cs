using BiliNative.App.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace BiliNative.App.Player.Controls;

/// <summary>
/// 选集 under the toolbar: the episodes of the collection or the parts of the video, folded down to the one being
/// played on request and shown last to first from the icon of the header; and the 相关推荐 heading that sets the
/// related videos apart from them.
/// </summary>
public sealed partial class PlayerRightPanel
{
    /// <summary>The list is open; folding it away holds for the videos that follow in the window.</summary>
    private bool _episodesOpen = true;

    private static readonly Brush Transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

    private static readonly Windows.UI.ViewManagement.UISettings SystemSettings = new();

    /// <summary>Length of the short line of the order icon, as a part of the long ones: 10 of 14.</summary>
    private const double ShortLine = 10.0 / 14;

    private static readonly TimeSpan LineDuration = TimeSpan.FromMilliseconds(220);

    /// <summary>The bottom line follows the top one by this much, so that the two read as a swap.</summary>
    private static readonly TimeSpan LineStagger = TimeSpan.FromMilliseconds(40);

    private Storyboard? _episodeOrderLines;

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
        EpisodeCards.Show(list, vm.EpisodeIndex, vm.EpisodesReversed);
        SyncEpisodeOrderButton();
        SyncEpisodesOpen();
        EpisodeCards.ScrollToCurrent();
    }

    /// <summary>The order of the list changed: it shows its first entry, the last of the collection when reversed.</summary>
    private void SyncEpisodeOrder()
    {
        var vm = ViewModel!;
        if (vm.Episodes is null)
        {
            return;
        }
        EpisodeCards.Show(vm.Episodes, vm.EpisodeIndex, vm.EpisodesReversed);
        SyncEpisodeOrderButton();
        if (EpisodeCards.IsFolded)
        {
            EpisodeCards.ScrollToCurrent();
        }
        else
        {
            EpisodeCards.ScrollToStart();
        }
    }

    private void SyncEpisodeOrderButton()
    {
        var reversed = ViewModel!.EpisodesReversed;
        var action = reversed ? "正序" : "倒序";
        BiliToolTip.SetText(EpisodeOrderButton, action);
        AutomationProperties.SetName(EpisodeOrderButton, action);
        // The lines traded under the pointer already draw the new order, which the flip with lines at rest keeps.
        EpisodeOrderFlip.ScaleY = reversed ? -1 : 1;
        TradeEpisodeOrderLines(traded: false, animate: false);
    }

    private void SyncEpisodesOpen()
    {
        // Folded, the box keeps the entry being played in view.
        if (EpisodeCards.IsFolded == _episodesOpen)
        {
            EpisodeCards.IsFolded = !_episodesOpen;
        }
        EpisodeToggleText.Text = _episodesOpen ? "收起" : "展开";
        EpisodeToggleRotation.Angle = _episodesOpen ? 180 : 0;
    }

    private void OnEpisodeHeaderTapped(object sender, TappedRoutedEventArgs e)
    {
        _episodesOpen = !_episodesOpen;
        SyncEpisodesOpen();
    }

    private void OnEpisodeOrderTapped(object sender, TappedRoutedEventArgs e)
    {
        // The icon is not the header: the list does not fold. Folded, it opens, as the point is to see the other end.
        e.Handled = true;
        if (ViewModel is not { Episodes: not null } vm)
        {
            return;
        }
        if (!_episodesOpen)
        {
            _episodesOpen = true;
            SyncEpisodesOpen();
        }
        vm.EpisodesReversed = !vm.EpisodesReversed;
    }

    private void OnEpisodeOrderPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        EpisodeOrderButton.Background = ThemeBrushes.Get(this, "GraphBgThickBrush");
        TradeEpisodeOrderLines(traded: true);
    }

    private void OnEpisodeOrderPointerExited(object sender, PointerRoutedEventArgs e)
    {
        EpisodeOrderButton.Background = Transparent;
        TradeEpisodeOrderLines(traded: false);
    }

    /// <summary>
    /// Gives the top line of the order icon the length of the bottom one and the other way round, which turns the icon
    /// into the other order; <paramref name="traded"/> false brings the lengths back.
    /// </summary>
    private void TradeEpisodeOrderLines(bool traded, bool animate = true)
    {
        // Stopping a storyboard drops the lengths back to their base values: keep the ones on screen to go on from.
        var (topNow, bottomNow) = (EpisodeOrderTopLine.ScaleX, EpisodeOrderBottomLine.ScaleX);
        _episodeOrderLines?.Stop();
        EpisodeOrderTopLine.ScaleX = topNow;
        EpisodeOrderBottomLine.ScaleX = bottomNow;
        var top = traded ? ShortLine : 1;
        var bottom = traded ? 1 : ShortLine;
        if (!animate || !SystemSettings.AnimationsEnabled)
        {
            EpisodeOrderTopLine.ScaleX = top;
            EpisodeOrderBottomLine.ScaleX = bottom;
            return;
        }
        _episodeOrderLines = new Storyboard();
        AddLineAnimation(EpisodeOrderTopLine, top, TimeSpan.Zero);
        AddLineAnimation(EpisodeOrderBottomLine, bottom, LineStagger);
        _episodeOrderLines.Begin();
    }

    private void AddLineAnimation(ScaleTransform line, double to, TimeSpan delay)
    {
        var animation = new DoubleAnimation
        {
            To = to,
            BeginTime = delay,
            Duration = LineDuration,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(animation, line);
        Storyboard.SetTargetProperty(animation, nameof(ScaleTransform.ScaleX));
        _episodeOrderLines!.Children.Add(animation);
    }

    private void SyncRelatedHeader() =>
        RelatedHeader.Visibility = ViewModel?.Related.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    private void OnEpisodeHeaderPointerEntered(object sender, PointerRoutedEventArgs e) =>
        EpisodeToggleText.Foreground = ThemeBrushes.Get(this, "BrandPinkBrush");

    private void OnEpisodeHeaderPointerExited(object sender, PointerRoutedEventArgs e) =>
        EpisodeToggleText.Foreground = ThemeBrushes.Get(this, "Text2Brush");
}
