using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI;

namespace BiliNative.App.Controls;

/// <summary>
/// Colour transition on a brush owned by one element (CSS <c>transition: color .2s</c>), so shared theme brushes
/// are never animated. Assign <see cref="Brush"/> to the element and call <see cref="To"/> with the target colour.
/// The transition is linear.
/// </summary>
internal sealed class ColorTransition
{
    public static readonly TimeSpan DefaultDuration = TimeSpan.FromMilliseconds(200);

    private readonly ColorAnimation _animation;
    private readonly Storyboard _storyboard = new();

    public ColorTransition(Color initial, TimeSpan? duration = null)
    {
        Brush = new SolidColorBrush(initial);
        _animation = new ColorAnimation
        {
            Duration = duration ?? DefaultDuration,
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(_animation, Brush);
        Storyboard.SetTargetProperty(_animation, "Color");
        _storyboard.Children.Add(_animation);
        _storyboard.Completed += (_, _) =>
        {
            // Commit the end colour as the base value so the next transition starts from what is shown.
            Set(_animation.To ?? Brush.Color);
            Completed?.Invoke(this, EventArgs.Empty);
        };
    }

    /// <summary>Raised when a transition reaches its target colour.</summary>
    public event EventHandler? Completed;

    public SolidColorBrush Brush { get; }

    /// <summary>Transitions from the colour currently shown to <paramref name="color"/>.</summary>
    public void To(Color color)
    {
        _animation.To = color;
        _storyboard.Begin();
    }

    /// <summary>Shows <paramref name="color"/> at once, cancelling a running transition.</summary>
    public void Set(Color color)
    {
        _storyboard.Stop();
        Brush.Color = color;
    }
}
