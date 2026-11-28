using BiliNative.Network.Models;

namespace BiliNative.App.Player;

/// <summary>A danmaku as typed and styled in the sending bar.</summary>
/// <param name="Color">RGB888 color.</param>
/// <param name="FontSize">18 small or 25 standard.</param>
/// <param name="Mode">Scroll, Top or Bottom.</param>
internal sealed record DanmakuDraft(string Text, int Color, int FontSize, DanmakuMode Mode)
{
    public const int SmallFontSize = 18;
    public const int StandardFontSize = 25;
    public const int MaxLength = 100;

    /// <summary>Colors of the style popup's palette, in its order.</summary>
    public static readonly int[] Palette =
    [
        0xFE0302, 0xFF7204, 0xFFAA02, 0xFFD302, 0xFFFF00, 0xA0EE00, 0x00CD00,
        0x019899, 0x4266BE, 0x89D5FF, 0xCC0273, 0x222222, 0x9B9B9B, 0xFFFFFF,
    ];
}
