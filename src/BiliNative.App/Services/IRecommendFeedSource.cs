using BiliNative.App.Models;

namespace BiliNative.App.Services;

/// <summary>Provides the home recommendation feed in batches.</summary>
public interface IRecommendFeedSource
{
    /// <summary>
    /// Loads the next batch. <paramref name="refresh"/> is true for the first batch after a (re)load,
    /// false for continuation batches.
    /// </summary>
    Task<IReadOnlyList<VideoCardItem>> LoadAsync(bool refresh, CancellationToken ct);
}
