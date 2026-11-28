using System.Collections.ObjectModel;
using BiliNative.App.Services;

namespace BiliNative.App.Player.Controls;

/// <summary>The replies under one top-level comment, loaded page by page.</summary>
/// <param name="loadPage">Loads the 1-based page <c>n</c> of the replies.</param>
internal sealed class CommentReplyList(Func<int, Task<ReplyPage>> loadPage)
{
    private readonly HashSet<long> _ids = [];
    private int _page;

    public ObservableCollection<VideoComment> Items { get; } = [];

    /// <summary>Total number of replies; null until the first page has loaded.</summary>
    public int? Total { get; private set; }

    public bool HasMore { get; private set; } = true;

    public bool IsLoading { get; private set; }

    public bool HasFailed { get; private set; }

    /// <summary>Raised on the UI thread whenever the state changes.</summary>
    public event Action? Changed;

    /// <summary>Puts a reply the account has just published at the top of the list.</summary>
    public void Prepend(VideoComment reply)
    {
        if (!_ids.Add(reply.Id))
        {
            return;
        }
        Items.Insert(0, reply);
        if (Total is { } total)
        {
            Total = total + 1;
        }
        Changed?.Invoke();
    }

    /// <summary>Loads the page after the last loaded one; also the retry after a failure.</summary>
    public async Task LoadNextAsync()
    {
        if (IsLoading || !HasMore)
        {
            return;
        }

        IsLoading = true;
        HasFailed = false;
        Changed?.Invoke();
        try
        {
            var page = await loadPage(_page + 1);
            _page++;
            Total = page.Total;
            HasMore = page.HasMore;
            // Replies posted meanwhile shift page boundaries and the account's own are already listed, so repeated
            // ids are dropped.
            foreach (var reply in page.Items)
            {
                if (_ids.Add(reply.Id))
                {
                    Items.Add(reply);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            HasFailed = true;
        }
        finally
        {
            IsLoading = false;
            Changed?.Invoke();
        }
    }
}
