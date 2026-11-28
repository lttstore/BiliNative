namespace BiliNative.Network.Models;

/// <summary>One page of the 综合热门 list.</summary>
/// <param name="NoMore">True when the server has no further page.</param>
public sealed record PopularPage(IReadOnlyList<VideoCard> Items, bool NoMore);

/// <summary>A video of a curated list with its curator note (weekly recommend reason or precious achievement).</summary>
public sealed record NotedVideo(VideoCard Video, string? Note);

/// <summary>An issue of 每周必看 as listed in the issue picker.</summary>
/// <param name="Subject">Issue headline, e.g. 等待一生的巨浪.</param>
/// <param name="Name">Issue name with its period, e.g. 2026第399期 11.06 - 11.12.</param>
public sealed record WeeklyIssue(int Number, string Subject, string Name);

/// <summary>The videos of one 每周必看 issue.</summary>
/// <param name="Label">Short label such as 第399期(1113更新).</param>
/// <param name="Reminder">Update schedule note such as 每周五晚18:00更新.</param>
public sealed record WeeklyIssueDetail(int Number, string Label, string? Reminder, IReadOnlyList<NotedVideo> Videos);

/// <summary>The 入站必刷 collection.</summary>
public sealed record PreciousCollection(string Title, string Explain, IReadOnlyList<NotedVideo> Videos);

/// <summary>A video ranking, ordered from rank 1.</summary>
/// <param name="Note">Explanation of how the ranking is made.</param>
public sealed record VideoRanking(string? Note, IReadOnlyList<VideoCard> Videos);

/// <summary>A season ranking (番剧 / 国创 / 纪录片 / 电影 / 电视剧), ordered from rank 1.</summary>
public sealed record SeasonRanking(string? Note, IReadOnlyList<PgcCard> Seasons);
