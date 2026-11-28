namespace BiliNative.App.Controls;

/// <summary>
/// Grid breakpoints of the client, evaluated against the full window client width (sidebar included).
/// See docs/ui-spec/02-main-window.md section 5.
/// </summary>
public static class Breakpoints
{
    public const double Xs = 1300;
    public const double Sm = 1500;
    public const double Md = 1700;
    public const double Lg = 1980;
    public const double Xl = 2200;

    /// <summary>Max width of `.i_wrapper` (content wrapper, 40px horizontal padding included).</summary>
    public const double WrapperMaxWidth = 1780;

    /// <summary>`col_3 col_sm_1_5`: 4 columns below 1500, 5 from 1500.</summary>
    public static int VideoGrid(double windowWidth) => windowWidth >= Sm ? 5 : 4;

    /// <summary>`col_2 col_sm_1_7`: vertical poster cards, 6 below 1500, 7 from 1500.</summary>
    public static int PosterGrid(double windowWidth) => windowWidth >= Sm ? 7 : 6;

    /// <summary>`col_6 col_md_4`: wide cards of the search results, 2 below 1700, 3 from 1700.</summary>
    public static int SearchCardGrid(double windowWidth) => windowWidth >= Md ? 3 : 2;

    /// <summary>`col_4 col_sm_3 col_lg_1_5`: dynamic video tab, 3 / 4 / 5.</summary>
    public static int DynamicVideoGrid(double windowWidth) => windowWidth >= Lg ? 5 : windowWidth >= Sm ? 4 : 3;
}
