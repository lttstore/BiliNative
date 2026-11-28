using BiliNative.App.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BiliNative.App.Player.Controls;

/// <summary>
/// Sub-page of the comment tab, in one of two forms. 「详情」 shows one top-level comment followed by all of its
/// replies; its comment box replies to the comment, or to the reply whose reply button was clicked last.
/// 「对话列表」 shows the conversation a reply belongs to, oldest reply first, and has no comment box. Both load page
/// by page as the list is scrolled.
/// </summary>
internal sealed partial class CommentDetailView : UserControl
{
    /// <summary>Scroll offset at which the comment box at the top has left the viewport.</summary>
    private const double ComposerBottom = 88;

    /// <summary>Distance from the end of the list within which the next page is loaded.</summary>
    private const double LoadMoreDistance = 200;

    private VideoComment? _root;
    private bool _isDialog;
    private CommentReplyList? _replies;
    private CommentActions? _actions;
    private CommentRowHost? _rowHost;
    private CommentRowHost? _dialogRowHost;

    /// <summary>The comment the box answers when it is not the top-level one itself.</summary>
    private VideoComment? _replyTo;

    public CommentDetailView()
    {
        InitializeComponent();
        ScrollLock = new ScrollOffsetLock(Scroller, ScrollContent);
        TopComposer.Mirror(BottomBar.Composer);
        TopComposer.PublishRequested += OnPublishRequested;
        BottomBar.Composer.PublishRequested += OnPublishRequested;
        BottomBar.TopRequested += () => Scroller.ChangeView(null, 0, null);
    }

    /// <summary>Holds the list in place while another page covers this one.</summary>
    public ScrollOffsetLock ScrollLock { get; }

    /// <summary>The back arrow was clicked.</summary>
    public event EventHandler? BackRequested;

    /// <summary>「查看对话」 of a reply was clicked.</summary>
    public event Action<VideoComment>? DialogRequested;

    /// <summary>
    /// Supplies the account's actions, the picture preview and the comment menu; called once, before the page is
    /// first opened.
    /// </summary>
    public void Initialize(
        CommentActions actions,
        Action<IReadOnlyList<CommentPicture>, int> showPictures,
        Action<VideoComment, FrameworkElement, Action> showMenu)
    {
        _actions = actions;
        _rowHost = new CommentRowHost
        {
            Actions = actions,
            ShowPictures = showPictures,
            ShowMenu = showMenu,
            Reply = comment => _ = BeginReplyAsync(comment),
            OpenDialog = comment => DialogRequested?.Invoke(comment),
        };
        _dialogRowHost = new CommentRowHost { Actions = actions, ShowPictures = showPictures, ShowMenu = showMenu };
    }

    /// <summary>Shows <paramref name="root"/> and its replies.</summary>
    /// <param name="loadReplies">Loads page <c>n</c> of the replies under the comment with the given id.</param>
    /// <param name="reply">Open with the comment box focused, ready for a reply to <paramref name="root"/>.</param>
    public void Open(VideoComment root, Func<long, int, Task<ReplyPage>> loadReplies, bool reply = false)
    {
        Close();
        _root = root;
        RootView.Bind(root, _rowHost!);
        var replies = Show(isDialog: false, new CommentReplyList(page => loadReplies(root.Id, page)));
        SetReplyTarget(reply ? root : null);
        ResetScroll();
        if (reply)
        {
            TopComposer.FocusInput();
        }
        _ = replies.LoadNextAsync();
    }

    /// <summary>Shows a conversation between replies.</summary>
    /// <param name="loadPage">Each call loads the next page of the conversation.</param>
    public void OpenDialog(Func<int, Task<ReplyPage>> loadPage)
    {
        Close();
        var replies = Show(isDialog: true, new CommentReplyList(loadPage));
        ResetScroll();
        _ = replies.LoadNextAsync();
    }

    private CommentReplyList Show(bool isDialog, CommentReplyList replies)
    {
        _isDialog = isDialog;
        _replies = replies;
        replies.Changed += OnRepliesChanged;
        TitleText.Text = isDialog ? "对话列表" : "详情";
        TopComposer.Visibility = RootView.Visibility = RootSeparator.Visibility = CountText.Visibility =
            isDialog ? Visibility.Collapsed : Visibility.Visible;
        ReplyRepeater.ItemsSource = replies.Items;
        return replies;
    }

    /// <summary>The offset left by the previous content is reset against the new one, which needs a layout pass first.</summary>
    private void ResetScroll()
    {
        UpdateLayout();
        Scroller.ChangeView(null, 0, null, true);
        UpdateBottomBar(0);
    }

    // A conversation has no comment box to pin.
    private void UpdateBottomBar(double offset) => BottomBar.Update(offset, _isDialog ? double.PositiveInfinity : ComposerBottom);

    /// <summary>Releases the shown comments.</summary>
    public void Close()
    {
        if (_replies is { } replies)
        {
            replies.Changed -= OnRepliesChanged;
        }
        ScrollLock.Release();
        _replies = null;
        _root = null;
        _replyTo = null;
        ReplyRepeater.ItemsSource = null;
        RootView.Unbind();
        TopComposer.Text = string.Empty;
    }

    private void OnRepliesChanged()
    {
        if (_replies is not { } replies)
        {
            return;
        }

        if (_root is { } root)
        {
            CountText.Text = $"相关回复共{replies.Total ?? root.ReplyCount}条";
        }
        FooterText.Text = replies switch
        {
            { IsLoading: true } => "加载中…",
            { HasFailed: true } => "加载失败，点击重试",
            { HasMore: false } => "没有更多评论",
            _ => string.Empty,
        };
        // A page that does not fill the viewport leaves nothing to scroll, so the check runs once it is laid out.
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, LoadMoreIfNearEnd);
    }

    private void LoadMoreIfNearEnd()
    {
        if (_replies is { HasFailed: false } replies && Scroller.ScrollableHeight - Scroller.VerticalOffset < LoadMoreDistance)
        {
            _ = replies.LoadNextAsync();
        }
    }

    private void OnViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        UpdateBottomBar(Scroller.VerticalOffset);
        if (!e.IsIntermediate)
        {
            LoadMoreIfNearEnd();
        }
    }

    private void OnReplyElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (_replies is { } replies && args.Index < replies.Items.Count)
        {
            ((CommentItemView)args.Element).Bind(replies.Items[args.Index], (_isDialog ? _dialogRowHost : _rowHost)!);
        }
    }

    private void OnReplyElementClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args) =>
        ((CommentItemView)args.Element).Unbind();

    private void OnFooterClick(object sender, RoutedEventArgs e)
    {
        if (_replies is { HasFailed: true } replies)
        {
            _ = replies.LoadNextAsync();
        }
    }

    private void OnBackClick(object sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Reply button of the shown comment or of one of its replies: the comment box answers it from now on.</summary>
    private async Task BeginReplyAsync(VideoComment comment)
    {
        if (_actions is not { } actions || _root is not { } root || !await actions.EnsureLoginAsync() || !ReferenceEquals(_root, root))
        {
            return;
        }
        SetReplyTarget(comment);
        (BottomBar.IsPinned ? BottomBar.Composer : TopComposer).FocusInput();
    }

    /// <summary>Null goes back to a plain reply to the shown comment, with one of the stock placeholders.</summary>
    private void SetReplyTarget(VideoComment? target)
    {
        _replyTo = target is null || ReferenceEquals(target, _root) ? null : target;
        if (target is null)
        {
            TopComposer.RotatePlaceholder();
        }
        else
        {
            TopComposer.SetPlaceholder($"回复 @{target.UserName} :");
        }
    }

    private async void OnPublishRequested(string text)
    {
        if (_actions is not { } actions || _root is not { } root || _replies is not { } replies || TopComposer.IsSending)
        {
            return;
        }
        TopComposer.IsSending = true;
        try
        {
            var posted = await actions.PostAsync(text, root, _replyTo);
            // The page may show another comment by now; the text of a failed reply stays for another try.
            if (posted is not null && ReferenceEquals(_replies, replies))
            {
                replies.Prepend(posted);
                TopComposer.Text = string.Empty;
                SetReplyTarget(null);
            }
        }
        finally
        {
            TopComposer.IsSending = false;
        }
    }
}
