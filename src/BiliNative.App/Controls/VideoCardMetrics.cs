namespace BiliNative.App.Controls;

/// <summary>
/// Video card text and spacing variables, switched by window width at 1367 / 2560
/// (docs/ui-spec/02-main-window.md section 6.1).
/// </summary>
internal sealed record VideoCardMetrics(
    double TitleFontSize,
    double TitleLineHeight,
    double SubFontSize,
    double SubLineHeight,
    double InfoMarginTop,
    double IconSize)
{
    /// <summary>Gap between the title block and the uploader row.</summary>
    public const double BottomRowMarginTop = 4;

    private static readonly VideoCardMetrics Compact = new(15, 22, 13, 16, 8, 18);
    private static readonly VideoCardMetrics Regular = new(15, 22, 13, 16, 10, 18);
    private static readonly VideoCardMetrics Large = new(16, 24, 14, 18, 12, 20);

    public static VideoCardMetrics For(double windowWidth)
        => windowWidth >= 2560 ? Large : windowWidth >= 1367 ? Regular : Compact;

    public double TitleBlockHeight => TitleLineHeight * 2;
}
