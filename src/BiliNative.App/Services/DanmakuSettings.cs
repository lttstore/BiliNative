namespace BiliNative.App.Services;

/// <summary>Danmaku preferences of the player's danmaku settings panel, kept in settings.json.</summary>
internal sealed class DanmakuSettings
{
    /// <summary>Highest index into the five display area steps (10%–100%).</summary>
    public const int MaxAreaIndex = 4;

    /// <summary>Highest index into the five scroll speeds (极慢–极快).</summary>
    public const int MaxSpeedIndex = 4;

    public const int MinOpacity = 10;
    public const int MaxOpacity = 100;

    public const int MinFontScale = 50;
    public const int MaxFontScale = 170;

    /// <summary>按类型过滤: 滚动.</summary>
    public bool BlockScroll { get; set; }

    /// <summary>按类型过滤: 固定 (top and bottom).</summary>
    public bool BlockTopBottom { get; set; }

    /// <summary>按类型过滤: 彩色.</summary>
    public bool BlockColor { get; set; }

    /// <summary>按类型过滤: 高级.</summary>
    public bool BlockAdvanced { get; set; }

    /// <summary>弹幕随屏幕缩放.</summary>
    public bool ScaleWithScreen { get; set; } = true;

    /// <summary>防挡字幕.</summary>
    public bool AvoidSubtitle { get; set; }

    /// <summary>智能防挡弹幕.</summary>
    public bool SmartShield { get; set; }

    /// <summary>显示区域: index into 10%, 25%, 50%, 75%, 100%.</summary>
    public int AreaIndex { get; set; } = 1;

    /// <summary>不透明度 in percent.</summary>
    public int Opacity { get; set; } = 70;

    /// <summary>弹幕字号 in percent.</summary>
    public int FontScale { get; set; } = 90;

    /// <summary>弹幕速度: index into 极慢, 较慢, 适中, 较快, 极快.</summary>
    public int SpeedIndex { get; set; } = 2;

    /// <summary>Clamps values out of range so a hand-edited file cannot break the danmaku layout.</summary>
    internal void Normalize()
    {
        AreaIndex = Math.Clamp(AreaIndex, 0, MaxAreaIndex);
        Opacity = Math.Clamp(Opacity, MinOpacity, MaxOpacity);
        FontScale = Math.Clamp(FontScale, MinFontScale, MaxFontScale);
        SpeedIndex = Math.Clamp(SpeedIndex, 0, MaxSpeedIndex);
    }
}
