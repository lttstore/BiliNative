namespace BiliNative.Network.Models;

/// <summary>Display mode of a danmaku. Raw modes 1-3 are all right-to-left scrolling.</summary>
public enum DanmakuMode
{
    Scroll = 1,
    Bottom = 4,
    Top = 5,

    /// <summary>Left-to-right scrolling.</summary>
    Reverse = 6,

    /// <summary>Positioned danmaku whose content is a JSON array (position, alpha, duration, text, motion).</summary>
    Advanced = 7,

    /// <summary>Script (code) danmaku.</summary>
    Code = 8,

    /// <summary>BAS danmaku.</summary>
    Bas = 9,
}

/// <summary>Danmaku pool.</summary>
public enum DanmakuPool
{
    Normal = 0,
    Subtitle = 1,
    Special = 2,
}

/// <summary>One danmaku of a segment (<c>DanmakuElem</c>).</summary>
public sealed record DanmakuItem
{
    public long Id { get; init; }

    /// <summary>Appearance time in milliseconds from the start of the part.</summary>
    public int ProgressMilliseconds { get; init; }

    public DanmakuMode Mode { get; init; } = DanmakuMode.Scroll;

    /// <summary>Font size in CSS pixels: 18 small, 25 standard, 36 large.</summary>
    public int FontSize { get; init; } = 25;

    /// <summary>RGB888 color.</summary>
    public int Color { get; init; } = 0xFFFFFF;

    /// <summary>Hash of the sender's mid.</summary>
    public string MidHash { get; init; } = string.Empty;

    public string Content { get; init; } = string.Empty;

    public DateTimeOffset PostedAt { get; init; }

    /// <summary>Smart-shield weight 0-10; higher means more valuable.</summary>
    public int Weight { get; init; }

    public DanmakuPool Pool { get; init; }

    /// <summary>Attribute bits: bit 0 protected, bit 1 live, bit 2 highly liked.</summary>
    public int Attributes { get; init; }

    /// <summary>Sent by the logged-in account from this client; never set on danmaku read from a segment.</summary>
    public bool IsOwn { get; init; }
}

/// <summary>A danmaku the server accepted.</summary>
/// <param name="Visible">False when the server keeps the danmaku from other viewers.</param>
public sealed record PostedDanmaku(long Id, bool Visible);
