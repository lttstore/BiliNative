using System.Collections.Specialized;
using System.ComponentModel;
using System.Numerics;
using BiliNative.App.Controls;
using BiliNative.App.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.ApplicationModel.DataTransfer;

namespace BiliNative.App.Player.Controls;

/// <summary>Right information panel (UgcRight): 简介 / 评论 tabs, UP info, toolbar, related list and comments.</summary>
public sealed partial class PlayerRightPanel : UserControl
{
    private readonly ColorTransition _introTabColor = new(default);
    private readonly ColorTransition _commentTabColor = new(default);
    private bool _expanded;
    private bool _introTabHovered;
    private bool _commentTabHovered;
    private bool _tabColorsShown;

    public PlayerRightPanel()
    {
        InitializeComponent();
        // Brushes go on the labels themselves: a colour animation on an inherited Foreground does not repaint text.
        IntroLabel.Foreground = _introTabColor.Brush;
        CommentLabel.Foreground = _commentTabColor.Brush;
        TabStrip.SizeChanged += (_, _) => MoveUnderline(animate: false);
        ListComposer.Mirror(ListBottomBar.Composer);
        ListComposer.PublishRequested += OnPublishComment;
        ListBottomBar.Composer.PublishRequested += OnPublishComment;
        ListBottomBar.TopRequested += () => CommentScroller.ChangeView(null, 0, null);
        _replyPage = new DetailPage(ReplyDetail, CommentList, new ScrollOffsetLock(CommentScroller, CommentListContent), DimBelow: true);
        // The reply page is opaque; dimming it would let the list show through.
        _dialogPage = new DetailPage(DialogDetail, ReplyDetail, ReplyDetail.ScrollLock, DimBelow: false);
        ReplyDetail.BackRequested += (_, _) => ClosePage(_replyPage, animate: true);
        ReplyDetail.DialogRequested += OpenDialog;
        DialogDetail.BackRequested += (_, _) => ClosePage(_dialogPage, animate: true);
        ElementCompositionPreview.SetIsTranslationEnabled(CommentList, true);
        ElementCompositionPreview.SetIsTranslationEnabled(ReplyDetail, true);
        ElementCompositionPreview.SetIsTranslationEnabled(DialogDetail, true);
        // The sliding pages stay inside the pane.
        CommentPane.SizeChanged += (_, e) =>
            CommentPane.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
        Loaded += (_, _) => RefreshTheme();
        ThemeBrushes.Track(this, () => RefreshTheme());
        InitializeLikeHold();
        InitializeFollowBubble();
        InitializeEpisodes();
    }

    public PlayerViewModel? ViewModel { get; private set; }

    /// <summary>「缓存」 toolbar button.</summary>
    public event EventHandler? DownloadRequested;

    /// <summary>A related video card was clicked.</summary>
    public event EventHandler<RelatedVideo>? RelatedVideoRequested;

    /// <summary>「分享」 toolbar button.</summary>
    public event EventHandler? ShareRequested;

    /// <summary>「点赞」 toolbar button.</summary>
    public event EventHandler? LikeRequested;

    /// <summary>「投币」 toolbar button.</summary>
    public event EventHandler? CoinRequested;

    /// <summary>「收藏」 toolbar button.</summary>
    public event EventHandler? FavoriteRequested;

    /// <summary>「+ 关注」 (true) or 「取消关注」 in the followed button's menu (false).</summary>
    public event EventHandler<bool>? FollowRequested;

    public void Initialize(PlayerViewModel viewModel)
    {
        ViewModel = viewModel;
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.Comments.CollectionChanged += OnCommentsChanged;
        viewModel.Related.CollectionChanged += (_, _) => SyncRelatedHeader();
        _commentActions = new CommentActions(viewModel, this);
        _commentRowHost = new CommentRowHost
        {
            Actions = _commentActions,
            ShowPictures = ShowPictures,
            ShowMenu = ShowCommentMenu,
            Reply = comment => _ = ReplyFromListAsync(comment),
            OpenReplies = comment => OpenReplyDetail(comment),
        };
        ReplyDetail.Initialize(_commentActions, ShowPictures, ShowCommentMenu);
        DialogDetail.Initialize(_commentActions, ShowPictures, ShowCommentMenu);
        viewModel.ToolbarFeedbackRequested += OnToolbarFeedback;
        viewModel.TripleFeedbackRequested += OnTripleFeedback;
        viewModel.FollowFeedbackRequested += OnFollowFeedback;
        Bindings.Update();
        SyncDetail();
        SyncTab();
        SyncToolbar();
        SyncFollow();
        SyncSort();
        SyncCommentCount();
        SyncCommentEnd();
        SyncEpisodes();
        SyncRelatedHeader();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerViewModel.Detail):
            case nameof(PlayerViewModel.Title):
                SyncDetail();
                SyncToolbar();
                break;
            case nameof(PlayerViewModel.PanelTab):
                SyncTab();
                break;
            case nameof(PlayerViewModel.Episodes):
            case nameof(PlayerViewModel.EpisodeIndex):
                SyncEpisodes();
                break;
            case nameof(PlayerViewModel.EpisodesReversed):
                SyncEpisodeOrder();
                break;
            case nameof(PlayerViewModel.IsLiked):
            case nameof(PlayerViewModel.IsCoined):
            case nameof(PlayerViewModel.IsFavorited):
            case nameof(PlayerViewModel.LikeCount):
            case nameof(PlayerViewModel.CoinCount):
            case nameof(PlayerViewModel.FavoriteCount):
                SyncToolbar();
                break;
            case nameof(PlayerViewModel.IsFollowing):
                SyncFollow();
                break;
            case nameof(PlayerViewModel.OwnerFans):
                SyncFans();
                break;
            case nameof(PlayerViewModel.CommentSort):
                SyncSort();
                break;
            case nameof(PlayerViewModel.CommentTotal):
                SyncCommentCount();
                break;
            case nameof(PlayerViewModel.HasMoreComments):
                SyncCommentEnd();
                break;
        }
    }

    #region Sync

    private void SyncDetail()
    {
        var vm = ViewModel!;
        var detail = vm.Detail;
        VideoTitle.Text = vm.Title;
        OwnerNameText.Text = detail?.Owner.Name ?? string.Empty;
        SyncFans();
        OwnerLikes.Text = detail is null ? string.Empty : PlayerFormat.Count(detail.Owner.Likes) + "点赞";
        OwnerAvatar.Fill = PlayerImages.Cover(detail?.Owner.Face, 44) is { } face
            ? new ImageBrush { ImageSource = face, Stretch = Stretch.UniformToFill }
            : null;
        ViewCountText.Text = detail is null ? "--" : PlayerFormat.Count(detail.Stat.View);
        DanmakuCountText.Text = detail is null ? "--" : PlayerFormat.Count(detail.Stat.Danmaku);
        PublishTimeText.Text = detail is null ? string.Empty : PlayerFormat.PublishTime(detail.PublishTime);
        BvidText.Text = detail?.Bvid ?? string.Empty;
        SyncDescription();
        DownloadButton.IsEnabled = detail is { Qualities.Count: > 0 };
        SetExpanded(false);
        HideFollowBubble();
        IntroScroller.ChangeView(null, 0, null, disableAnimation: true);
    }

    private void SyncToolbar()
    {
        var vm = ViewModel!;
        var stat = vm.Detail?.Stat;
        LikeButton.Content = stat is null ? "--" : PlayerFormat.Count(vm.LikeCount);
        CoinButton.Content = stat is null ? "--" : PlayerFormat.Count(vm.CoinCount);
        FavoriteButton.Content = stat is null ? "--" : PlayerFormat.Count(vm.FavoriteCount);
        ShareButton.Content = stat is { Share: > 0 } ? PlayerFormat.Count(stat.Share) : "分享";
        SetOn(LikeButton, vm.IsLiked);
        SetOn(CoinButton, vm.IsCoined);
        SetOn(FavoriteButton, vm.IsFavorited);

        static void SetOn(Button button, bool on)
        {
            if (on)
            {
                button.Foreground = ThemeBrushes.Get(button, "BrandPinkBrush");
            }
            else
            {
                button.ClearValue(ForegroundProperty);
            }
        }
    }

    private void SyncFans()
    {
        var vm = ViewModel!;
        OwnerFans.Text = vm.Detail is null ? string.Empty : PlayerFormat.Count(vm.OwnerFans) + "粉丝";
    }

    private void SyncFollow()
    {
        var following = ViewModel!.IsFollowing;
        FollowText.Text = following ? "已关注" : "+ 关注";
        FollowButton.Background = ThemeBrushes.Get(FollowButton, following ? "GraphBgRegularBrush" : "BrandPinkBrush");
        FollowButton.Foreground = following ? ThemeBrushes.Get(FollowButton, "Text2Brush") : new SolidColorBrush(Microsoft.UI.Colors.White);
        VisualStateManager.GoToState(FollowButton, following ? "Following" : "NotFollowing", false);
    }

    private void SyncSort()
    {
        var hot = ViewModel!.CommentSort == CommentSort.Hot;
        SortHotButton.Foreground = ThemeBrushes.Get(SortHotButton, hot ? "Text1Brush" : "Text3Brush");
        SortNewButton.Foreground = ThemeBrushes.Get(SortNewButton, hot ? "Text3Brush" : "Text1Brush");
        SortHotButton.FontWeight = hot ? FontWeights.SemiBold : FontWeights.Normal;
        SortNewButton.FontWeight = hot ? FontWeights.Normal : FontWeights.SemiBold;
    }

    /// <summary>「没有更多评论」 closes a list that has loaded to its end.</summary>
    private void SyncCommentEnd()
    {
        var vm = ViewModel!;
        CommentEndText.Visibility = !vm.HasMoreComments && vm.Comments.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SyncCommentCount()
    {
        var total = ViewModel!.CommentTotal;
        CommentCountText.Text = total > 0 ? PlayerFormat.Count(total) : string.Empty;
    }

    private void SyncTab()
    {
        var intro = ViewModel!.PanelTab == PlayerPanelTab.Intro;
        IntroScroller.Visibility = intro ? Visibility.Visible : Visibility.Collapsed;
        CommentPane.Visibility = intro ? Visibility.Collapsed : Visibility.Visible;
        if (!intro && _commentTopPending)
        {
            _commentTopPending = false;
            CommentScroller.UpdateLayout();
            CommentScroller.ChangeView(null, 0, null, true);
        }
        UpdateTabColors();
        UpdateBackToTop();
        MoveUnderline(animate: true);
    }

    /// <summary>Re-resolves code-assigned theme brushes after the window theme changed.</summary>
    public void RefreshTheme()
    {
        if (ViewModel is null)
        {
            return;
        }
        SyncTab();
        SyncToolbar();
        SyncFollow();
        SyncSort();
        SyncDescription();
    }

    #endregion

    #region Tabs

    private void MoveUnderline(bool animate)
    {
        if (ViewModel is null || TabStrip.ActualWidth <= 0)
        {
            return;
        }
        var label = ViewModel.PanelTab == PlayerPanelTab.Intro ? (FrameworkElement)IntroTab : CommentLabel;
        var bounds = label.TransformToVisual(TabStrip).TransformBounds(new Windows.Foundation.Rect(0, 0, label.ActualWidth, label.ActualHeight));
        var textCenter = label == IntroTab ? bounds.X + (bounds.Width - IntroTab.Padding.Right) / 2 : bounds.X + bounds.Width / 2;
        var target = textCenter - TabUnderline.Width / 2;
        if (!animate)
        {
            UnderlineOffset.X = target;
            return;
        }
        var animation = new DoubleAnimation
        {
            To = target,
            Duration = TimeSpan.FromMilliseconds(200),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(animation, UnderlineOffset);
        Storyboard.SetTargetProperty(animation, "X");
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        storyboard.Begin();
    }

    /// <summary>Tab text is brand_pink while hovered or selected, text1 otherwise.</summary>
    private void UpdateTabColors()
    {
        var intro = ViewModel?.PanelTab != PlayerPanelTab.Comments;
        var pink = ThemeBrushes.GetColor(IntroTab, "BrandPinkBrush");
        var text = ThemeBrushes.GetColor(IntroTab, "Text1Brush");
        var introColor = intro || _introTabHovered ? pink : text;
        var commentColor = !intro || _commentTabHovered ? pink : text;
        if (_tabColorsShown)
        {
            _introTabColor.To(introColor);
            _commentTabColor.To(commentColor);
        }
        else
        {
            _tabColorsShown = true;
            _introTabColor.Set(introColor);
            _commentTabColor.Set(commentColor);
        }
    }

    private void OnTabPointerEntered(object sender, PointerRoutedEventArgs e) => SetTabHovered(sender, true);

    private void OnTabPointerExited(object sender, PointerRoutedEventArgs e) => SetTabHovered(sender, false);

    private void SetTabHovered(object sender, bool hovered)
    {
        if (ReferenceEquals(sender, IntroTab))
        {
            _introTabHovered = hovered;
        }
        else
        {
            _commentTabHovered = hovered;
        }
        UpdateTabColors();
    }

    private void OnIntroTabClick(object sender, RoutedEventArgs e) => ViewModel!.PanelTab = PlayerPanelTab.Intro;

    private void OnCommentTabClick(object sender, RoutedEventArgs e) => ViewModel!.PanelTab = PlayerPanelTab.Comments;

    #endregion

    #region Intro

    private void SetExpanded(bool expanded)
    {
        _expanded = expanded;
        VideoTitle.MaxLines = expanded ? 0 : 2;
        VideoTitle.MaxWidth = expanded ? 300 : 265.6;
        ExpandedDetail.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        ExpandArrowRotation.Angle = expanded ? 180 : 0;
    }

    private void OnExpandClick(object sender, RoutedEventArgs e) => SetExpanded(!_expanded);

    /// <summary>The uploader's avatar and name open the uploader's space over the video.</summary>
    private void OnOwnerTapped(object sender, TappedRoutedEventArgs e)
    {
        if (ViewModel?.Detail?.Owner.Mid is long mid and > 0)
        {
            Navigation.SpaceNavigation.Open(mid);
        }
    }

    // Pink hover for a text, a control, or every text and control in a panel (e.g. an icon + name row). The resting
    // colour comes from the element's style, so clearing the local value restores it.
    private void OnPinkHoverEntered(object sender, PointerRoutedEventArgs e)
        => SetPinkHover((UIElement)sender, ThemeBrushes.Get((FrameworkElement)sender, "BrandPinkBrush"));

    private void OnPinkHoverExited(object sender, PointerRoutedEventArgs e) => SetPinkHover((UIElement)sender, null);

    private static void SetPinkHover(UIElement element, Brush? pink)
    {
        switch (element)
        {
            case TextBlock text when pink is null:
                text.ClearValue(TextBlock.ForegroundProperty);
                break;
            case TextBlock text:
                text.Foreground = pink;
                break;
            case Control control when pink is null:
                control.ClearValue(Control.ForegroundProperty);
                break;
            case Control control:
                control.Foreground = pink;
                break;
            case Panel panel:
                foreach (var child in panel.Children)
                {
                    SetPinkHover(child, pink);
                }
                break;
        }
    }

    /// <summary>「+ 关注」 follows; the followed button opens its menu, where 取消关注 unfollows.</summary>
    private void OnFollowClick(object sender, RoutedEventArgs e)
    {
        if (!ViewModel!.IsFollowing)
        {
            FollowRequested?.Invoke(this, true);
            return;
        }
        var unfollow = new Button
        {
            Content = "取消关注",
            Width = 142,
            Style = (Style)Resources["PlayerFloatMenuItemStyle"],
        };
        var menu = new Flyout
        {
            Content = unfollow,
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight,
            FlyoutPresenterStyle = (Style)Resources["FloatMenuPresenterStyle"],
        };
        unfollow.Click += (_, _) =>
        {
            menu.Hide();
            FollowRequested?.Invoke(this, false);
        };
        menu.ShowAt(FollowButton);
    }

    private void OnCoinClick(object sender, RoutedEventArgs e) => CoinRequested?.Invoke(this, EventArgs.Empty);

    private void OnFavoriteClick(object sender, RoutedEventArgs e) => FavoriteRequested?.Invoke(this, EventArgs.Empty);

    private void OnDownloadClick(object sender, RoutedEventArgs e) => DownloadRequested?.Invoke(this, EventArgs.Empty);

    private void OnShareClick(object sender, RoutedEventArgs e) => ShareRequested?.Invoke(this, EventArgs.Empty);

    private void OnRelatedClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is RelatedVideo video)
        {
            RelatedVideoRequested?.Invoke(this, video);
        }
    }

    private void OnIntroViewChanged(object? sender, ScrollViewerViewChangedEventArgs e) => UpdateBackToTop();

    private void UpdateBackToTop()
    {
        var show = IntroScroller.Visibility == Visibility.Visible && IntroScroller.VerticalOffset > 200;
        BackToTopButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnBackToTopClick(object sender, RoutedEventArgs e) => IntroScroller.ChangeView(null, 0, null);

    /// <summary>稍后再看: adds the video, or removes it when it was added during this run.</summary>
    private async void OnWatchLaterClick(object sender, RoutedEventArgs e)
    {
        MoreFlyout.Hide();
        if (ViewModel!.Detail is { } detail && await WatchLaterList.ToggleAsync(this, detail.Aid) is { } message)
        {
            ViewModel.ShowToast(message);
        }
    }

    private void OnReloadClick(object sender, RoutedEventArgs e)
    {
        MoreFlyout.Hide();
        ViewModel!.Reload();
    }

    #endregion

    #region Comments

    /// <summary>Scroll offset at which the comment box at the top of the list has left the viewport.</summary>
    private const double ListComposerBottom = 116;

    private static readonly TimeSpan DetailSlideDuration = TimeSpan.FromMilliseconds(250);

    /// <summary>Share of the pane width the list moves left while the detail page covers it.</summary>
    private const float ListShift = 0.25f;

    /// <summary>Opacity of the list under the detail page.</summary>
    private const float ListDimOpacity = 0.5f;

    /// <summary>Width of the pane before its first layout.</summary>
    private const float DefaultPaneWidth = 380;

    private readonly DetailPage _replyPage;
    private readonly DetailPage _dialogPage;
    private CommentActions? _commentActions;
    private CommentRowHost? _commentRowHost;

    /// <summary>The comment list was replaced while its pane was hidden and has yet to go to its top.</summary>
    private bool _commentTopPending;

    /// <summary>A sub-page of the comment tab and the page it slides over.</summary>
    /// <param name="BelowScroll">Keeps the list of the covered page where the user left it.</param>
    /// <param name="DimBelow">The covered page is dimmed as well as moved aside.</param>
    private sealed record DetailPage(CommentDetailView View, UIElement Below, ScrollOffsetLock BelowScroll, bool DimBelow)
    {
        /// <summary>Counts opens and closes, so a finished slide-out knows whether it is still wanted.</summary>
        public int Transition { get; set; }

        public bool IsOpen => View.Visibility == Visibility.Visible;
    }

    /// <summary>A comment picture was clicked: the pictures of the comment and the index of the clicked one.</summary>
    internal event Action<IReadOnlyList<CommentPicture>, int>? PicturePreviewRequested;

    /// <summary>Raised when a comment box that held the keyboard focus goes away.</summary>
    public event EventHandler? FocusReturnRequested;

    private void ShowPictures(IReadOnlyList<CommentPicture> pictures, int index) => PicturePreviewRequested?.Invoke(pictures, index);

    private void OnCommentElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args) =>
        ((CommentItemView)args.Element).Bind(ViewModel!.Comments[args.Index], _commentRowHost!);

    private void OnCommentElementClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args) =>
        ((CommentItemView)args.Element).Unbind();

    private void OnCommentsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // The list is reset for another video or sort order, which the shown comment no longer belongs to; the new
        // list starts at its top.
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            _replyPage.BelowScroll.Release();
            ClosePage(_replyPage, animate: false);
            // A hidden pane is not laid out and keeps its offset through the change of its content; the list then
            // goes to its top when the pane is shown.
            _commentTopPending = CommentPane.Visibility != Visibility.Visible;
            CommentScroller.ChangeView(null, 0, null, true);
        }
        SyncCommentEnd();
    }

    /// <summary>Reply button of a comment in the list: its detail page opens with the comment box ready for the reply.</summary>
    private async Task ReplyFromListAsync(VideoComment comment)
    {
        if (await _commentActions!.EnsureLoginAsync() && ViewModel!.Comments.Contains(comment))
        {
            OpenReplyDetail(comment, reply: true);
        }
    }

    /// <summary>Opens the reply detail page of a comment over the list.</summary>
    /// <param name="reply">Open with the comment box focused, ready for a reply to the comment.</param>
    private void OpenReplyDetail(VideoComment comment, bool reply = false)
    {
        ClosePage(_dialogPage, animate: false);
        OpenPage(_replyPage, () => ReplyDetail.Open(comment, ViewModel!.LoadRepliesAsync, reply));
    }

    /// <summary>「查看对话」 of a reply: its conversation opens over the reply detail page.</summary>
    private void OpenDialog(VideoComment reply)
    {
        if (ViewModel!.Detail is not null)
        {
            OpenPage(_dialogPage, () => DialogDetail.OpenDialog(ViewModel.CreateDialogLoader(reply)));
        }
    }

    /// <summary>
    /// Slides the page in from the right over the one below it, which stays scrolled where the user left it.
    /// </summary>
    /// <param name="show">Fills the page with what it is opened for.</param>
    private void OpenPage(DetailPage page, Action show)
    {
        var fromEdge = !page.IsOpen;
        if (fromEdge)
        {
            page.BelowScroll.Hold();
        }
        page.View.Visibility = Visibility.Visible;
        page.View.IsHitTestVisible = true;
        show();
        page.Transition++;
        if (fromEdge)
        {
            PlacePage(page, open: false);
        }
        SlidePage(page, open: true);
    }

    /// <param name="animate">Slide the page out to the right; false removes it at once.</param>
    private void ClosePage(DetailPage page, bool animate)
    {
        if (!page.IsOpen)
        {
            return;
        }
        // The conversation lies over the reply page and goes with it.
        if (ReferenceEquals(page, _replyPage))
        {
            ClosePage(_dialogPage, animate: false);
        }
        var transition = ++page.Transition;
        // A page on its way out takes no more input: clicks go to the page below, the keyboard back to the window.
        page.View.IsHitTestVisible = false;
        if (HasFocusWithin(page.View))
        {
            FocusReturnRequested?.Invoke(this, EventArgs.Empty);
        }
        // The page below is uncovered exactly where it was left.
        page.BelowScroll.Restore();
        if (!animate || CommentPane.Visibility != Visibility.Visible)
        {
            PlacePage(page, open: false);
            RemovePage(page);
            return;
        }
        SlidePage(page, open: false).Completed += (_, _) =>
        {
            // Reopened meanwhile: the page is sliding back in.
            if (transition == page.Transition)
            {
                RemovePage(page);
            }
        };
    }

    private void RemovePage(DetailPage page)
    {
        page.View.Visibility = Visibility.Collapsed;
        page.View.Close();
        // The hold ends once the layout without the page has settled; scrolling by the user has ended it already.
        page.BelowScroll.Restore();
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!page.IsOpen)
            {
                page.BelowScroll.Restore();
                page.BelowScroll.Release();
            }
        });
    }

    private float PaneWidth => CommentPane.ActualWidth > 0 ? (float)CommentPane.ActualWidth : DefaultPaneWidth;

    /// <summary>
    /// Animates the page and the one below it from wherever they are to the open or closed arrangement, so a slide
    /// interrupted half-way turns around smoothly. The returned batch completes when the slide has ended.
    /// </summary>
    private Microsoft.UI.Composition.CompositionScopedBatch SlidePage(DetailPage page, bool open)
    {
        var front = ElementCompositionPreview.GetElementVisual(page.View);
        var below = ElementCompositionPreview.GetElementVisual(page.Below);
        var compositor = front.Compositor;
        var easeOut = compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0), new Vector2(0, 1));
        var width = PaneWidth;

        var batch = compositor.CreateScopedBatch(Microsoft.UI.Composition.CompositionBatchTypes.Animation);
        var slide = compositor.CreateVector3KeyFrameAnimation();
        slide.Duration = DetailSlideDuration;
        slide.InsertKeyFrame(1, new Vector3(open ? 0 : width, 0, 0), easeOut);
        front.StartAnimation("Translation", slide);

        var shift = compositor.CreateVector3KeyFrameAnimation();
        shift.Duration = DetailSlideDuration;
        shift.InsertKeyFrame(1, new Vector3(open ? -width * ListShift : 0, 0, 0), easeOut);
        below.StartAnimation("Translation", shift);

        if (page.DimBelow)
        {
            var dim = compositor.CreateScalarKeyFrameAnimation();
            dim.Duration = DetailSlideDuration;
            dim.InsertKeyFrame(1, open ? ListDimOpacity : 1, easeOut);
            below.StartAnimation("Opacity", dim);
        }
        batch.End();
        return batch;
    }

    /// <summary>Puts the page and the one below it in the open or closed arrangement without animation.</summary>
    private void PlacePage(DetailPage page, bool open)
    {
        var front = ElementCompositionPreview.GetElementVisual(page.View);
        var below = ElementCompositionPreview.GetElementVisual(page.Below);
        var width = PaneWidth;
        front.StopAnimation("Translation");
        below.StopAnimation("Translation");
        front.Properties.InsertVector3("Translation", new Vector3(open ? 0 : width, 0, 0));
        below.Properties.InsertVector3("Translation", new Vector3(open ? -width * ListShift : 0, 0, 0));
        if (page.DimBelow)
        {
            below.StopAnimation("Opacity");
            below.Opacity = open ? ListDimOpacity : 1;
        }
    }

    /// <summary>「⋮」 of a comment: a menu with 「复制评论」.</summary>
    /// <param name="closed">Called when the menu has closed.</param>
    private void ShowCommentMenu(VideoComment comment, FrameworkElement anchor, Action closed)
    {
        var copy = new Button
        {
            Content = "复制评论",
            Width = 112,
            Style = (Style)Resources["PlayerFloatMenuItemStyle"],
        };
        var menu = new Flyout
        {
            Content = copy,
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight,
            FlyoutPresenterStyle = (Style)Resources["FloatMenuPresenterStyle"],
        };
        copy.Click += (_, _) =>
        {
            menu.Hide();
            CopyComment(comment);
        };
        menu.Closed += (_, _) => closed();
        menu.ShowAt(anchor);
    }

    private void CopyComment(VideoComment comment) => CopyText(comment.Content);

    /// <summary>Puts the text on the clipboard and says whether that worked.</summary>
    private void CopyText(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        try
        {
            Clipboard.SetContent(package);
            Clipboard.Flush();
            ViewModel!.ShowToast("复制成功");
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            AppLog.Write("panel", $"clipboard failed: {ex.Message}");
            ViewModel!.ShowToast("复制失败，请重试");
        }
    }

    private bool HasFocusWithin(DependencyObject ancestor)
    {
        var element = XamlRoot is null ? null : FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        while (element is not null && !ReferenceEquals(element, ancestor))
        {
            element = VisualTreeHelper.GetParent(element);
        }
        return element is not null;
    }

    private void OnSortHotClick(object sender, RoutedEventArgs e) => _ = ViewModel!.SetCommentSortAsync(CommentSort.Hot);

    private void OnSortNewClick(object sender, RoutedEventArgs e) => _ = ViewModel!.SetCommentSortAsync(CommentSort.Newest);

    private void OnCommentViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        ListBottomBar.Update(CommentScroller.VerticalOffset, ListComposerBottom);
        if (!e.IsIntermediate && CommentScroller.ScrollableHeight - CommentScroller.VerticalOffset < 200)
        {
            _ = ViewModel!.LoadMoreCommentsAsync();
        }
    }

    /// <summary>「发布」 of the list's comment box: a new top-level comment, which then leads the list.</summary>
    private async void OnPublishComment(string text)
    {
        if (_commentActions is not { } actions || ListComposer.IsSending)
        {
            return;
        }
        ListComposer.IsSending = true;
        try
        {
            // The text of a failed comment stays for another try.
            if (await actions.PostAsync(text) is not null)
            {
                ListComposer.Text = string.Empty;
                CommentScroller.ChangeView(null, 0, null);
            }
        }
        finally
        {
            ListComposer.IsSending = false;
        }
    }

    #endregion
}
