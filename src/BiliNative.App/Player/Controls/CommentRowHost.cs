using BiliNative.App.Services;
using Microsoft.UI.Xaml;

namespace BiliNative.App.Player.Controls;

/// <summary>What a comment row asks of the page it is shown on.</summary>
internal sealed class CommentRowHost
{
    /// <summary>Like and dislike.</summary>
    public required CommentActions Actions { get; init; }

    /// <summary>Opens the picture at the given index of a comment's pictures in the lightbox.</summary>
    public required Action<IReadOnlyList<CommentPicture>, int> ShowPictures { get; init; }

    /// <summary>
    /// Opens the menu of the comment at the given element and calls the last argument when the menu has closed.
    /// </summary>
    public required Action<VideoComment, FrameworkElement, Action> ShowMenu { get; init; }

    /// <summary>The reply button of the comment was clicked. A row shows the button only when this is given.</summary>
    public Action<VideoComment>? Reply { get; init; }

    /// <summary>
    /// Opens the reply detail page of the comment. The reply box of a row is shown only when this is given.
    /// </summary>
    public Action<VideoComment>? OpenReplies { get; init; }

    /// <summary>
    /// Opens the conversation a reply belongs to. 「查看对话」 is shown only when this is given.
    /// </summary>
    public Action<VideoComment>? OpenDialog { get; init; }
}
