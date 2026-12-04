using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;

namespace BiliNative.App.Controls;

/// <summary>
/// Pins an element inside the content of a <see cref="ScrollViewer"/> to the top of the scroll area once the scroll
/// offset passes <c>start</c>: the element is shifted down by <c>max(0, offset - start)</c>.
/// </summary>
/// <remarks>
/// The ScrollViewer scrolls on the compositor, while <see cref="ScrollViewer.ViewChanged"/> reaches the UI thread
/// late, by several frames when the UI thread is busy. The shift therefore has two parts. The element's
/// <see cref="TranslateTransform"/> carries the shift as of the last ViewChanged, which keeps layout and hit testing
/// right. An expression on the element's composition Translation adds the difference between that value and the
/// shift for the compositor's current offset, so the element stays in place on every rendered frame. Both parts are
/// written on the UI thread and committed together, so the difference is zero whenever the view is at rest.
/// </remarks>
internal sealed class ScrollPin
{
    private readonly ScrollViewer _scroller;
    private readonly UIElement _element;
    private readonly TranslateTransform _shift;
    private readonly Func<double> _start;

    // Expressions hold no strong references to their parameters.
    private CompositionPropertySet? _scrollProperties;
    private CompositionPropertySet? _properties;
    private float _appliedStart = float.NaN;
    private float _appliedShift = float.NaN;

    /// <param name="scroller">The ScrollViewer whose content holds <paramref name="element"/>.</param>
    /// <param name="element">The pinned element; <paramref name="shift"/> is its RenderTransform.</param>
    /// <param name="shift">Render transform of <paramref name="element"/> that carries the shift.</param>
    /// <param name="start">Scroll offset at which the element reaches the top of the scroll area.</param>
    public ScrollPin(ScrollViewer scroller, UIElement element, TranslateTransform shift, Func<double> start)
    {
        _scroller = scroller;
        _element = element;
        _shift = shift;
        _start = start;

        scroller.ViewChanged += (_, _) => Update();
        // The start moves with the layout above the element (a header that loads or collapses).
        scroller.LayoutUpdated += (_, _) => Update();
        if (scroller.IsLoaded)
        {
            Attach();
        }
        else
        {
            scroller.Loaded += OnScrollerLoaded;
        }
    }

    private void OnScrollerLoaded(object sender, RoutedEventArgs e)
    {
        _scroller.Loaded -= OnScrollerLoaded;
        Attach();
    }

    private void Attach()
    {
        _scrollProperties = ElementCompositionPreview.GetScrollViewerManipulationPropertySet(_scroller);
        var compositor = _scrollProperties.Compositor;
        _properties = compositor.CreatePropertySet();
        _properties.InsertScalar("Start", 0);
        _properties.InsertScalar("Shift", 0);

        // Scroll.Translation.Y is the negated scroll offset the compositor renders.
        var expression = compositor.CreateExpressionAnimation(
            "Vector3(0, Max(0, -Scroll.Translation.Y - Pin.Start) - Pin.Shift, 0)");
        expression.SetReferenceParameter("Scroll", _scrollProperties);
        expression.SetReferenceParameter("Pin", _properties);

        ElementCompositionPreview.SetIsTranslationEnabled(_element, true);
        ElementCompositionPreview.GetElementVisual(_element).StartAnimation("Translation", expression);
        Update();
    }

    /// <summary>Applies the shift for the current scroll offset and start.</summary>
    public void Update()
    {
        var start = _start();
        var shift = Math.Max(0, _scroller.VerticalOffset - start);
        if (_shift.Y != shift)
        {
            _shift.Y = shift;
        }
        if (_properties is null)
        {
            return;
        }
        if ((float)start != _appliedStart)
        {
            _appliedStart = (float)start;
            _properties.InsertScalar("Start", _appliedStart);
        }
        if ((float)shift != _appliedShift)
        {
            _appliedShift = (float)shift;
            _properties.InsertScalar("Shift", _appliedShift);
        }
    }
}
