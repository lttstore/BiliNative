namespace BiliNative.Network.Models;

/// <summary>A season (番剧 / 影视) card.</summary>
/// <param name="CoverUrl">Cover (https): vertical 3:4 poster or horizontal 16:9 still, depending on the source.</param>
/// <param name="Subtitle">Line under the title (short description or episode progress); empty when none.</param>
/// <param name="BadgeText">Corner badge text such as 独家 or 大会员; null when none.</param>
/// <param name="BadgeImageUrl">Corner badge image (https) drawn instead of the text when present.</param>
/// <param name="BadgeColor">Badge background as #RRGGBB; null when none.</param>
/// <param name="CornerText">Bottom right cover text, a score such as 9.6 or a note such as 更新至第10集.</param>
/// <param name="CornerTextColor">Colour of <paramref name="CornerText"/> as #RRGGBB; null for white.</param>
/// <param name="Url">Web page of the season (https).</param>
public sealed record PgcCard(
    long SeasonId,
    string Title,
    string CoverUrl,
    string Subtitle,
    string? BadgeText,
    string? BadgeImageUrl,
    string? BadgeColor,
    string? CornerText,
    string? CornerTextColor,
    string Url);

/// <summary>Kind of a section of the 追番 / 影视 home tabs.</summary>
public enum PgcModuleStyle
{
    /// <summary>The viewer's followed seasons (横版卡, one row); empty while anonymous.</summary>
    Follow,

    /// <summary>Vertical poster cards, one row.</summary>
    VerticalCard,

    /// <summary>Horizontal cards, one row.</summary>
    Card,

    /// <summary>猜你喜欢: horizontal cards continued by <see cref="Apis.PgcApi.GetTabAsync"/> with a cursor.</summary>
    Feed,
}

/// <summary>A titled section of the 追番 / 影视 home tabs.</summary>
public sealed record PgcModule(long Id, string Title, PgcModuleStyle Style, IReadOnlyList<PgcCard> Items);

/// <summary>Which PGC home tab to load.</summary>
public enum PgcTabKind
{
    /// <summary>追番.</summary>
    Bangumi,

    /// <summary>影视.</summary>
    Cinema,
}

/// <summary>One answer of a PGC home tab.</summary>
/// <param name="NextCursor">Cursor of the next 猜你喜欢 page.</param>
public sealed record PgcTabPage(IReadOnlyList<PgcModule> Modules, bool HasNext, string NextCursor);
