using Microsoft.UI.Xaml.Controls;

namespace BiliNative.App.Player.Controls;

/// <summary>The mark shown over a paused picture, drawn 4:3 and scaled to the size it is given.</summary>
public sealed partial class PausedMark : UserControl
{
    /// <summary>Width of the mark for a height of 1.</summary>
    public const double AspectRatio = 4.0 / 3;

    public PausedMark() => InitializeComponent();
}
