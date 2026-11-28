namespace BiliNative.App.Models;

/// <summary>Layout of a <see cref="Controls.MediaCard"/>.</summary>
public enum MediaCardShape
{
    /// <summary>`bili-live-card`: 16:9 cover, 15px title, anchor name.</summary>
    Live,

    /// <summary>`bili-bangumi-card` horizontal: 16:9 cover, 14px title, 12px subtitle.</summary>
    Horizontal,

    /// <summary>`bili-bangumi-card` vertical: 3:4 poster, 14px title, 12px subtitle.</summary>
    Vertical,
}

/// <summary>Data shown by a live room or season card; clicking it opens <paramref name="Link"/> in the browser.</summary>
/// <param name="StatsLeft">Popularity count at the bottom left of the cover (live rooms), shown with the viewer icon.</param>
/// <param name="StatsRight">Text at the bottom right of the cover: area name, score or episode note.</param>
/// <param name="StatsRightColor">Colour of <paramref name="StatsRight"/> as #RRGGBB; null for white.</param>
/// <param name="BadgeText">Corner badge text, drawn on <paramref name="BadgeColor"/> when no badge image is given.</param>
/// <param name="BadgeImageUrl">Corner badge image (22 high) at the top right of the cover.</param>
/// <param name="Rank">Ranking position shown at the top left; 0 shows none.</param>
/// <param name="TitleSegments">The title split into runs whose keyword matches are highlighted (search results); null shows <paramref name="Title"/>.</param>
public sealed record MediaCardItem(
    MediaCardShape Shape,
    string Title,
    string? CoverUrl,
    string Subtitle,
    Uri Link,
    string? StatsLeft = null,
    string? StatsRight = null,
    string? StatsRightColor = null,
    string? BadgeText = null,
    string? BadgeImageUrl = null,
    string? BadgeColor = null,
    int Rank = 0,
    IReadOnlyList<BiliNative.Network.Models.TextSegment>? TitleSegments = null);
