using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace BiliNative.App.Player.Controls;

/// <summary>
/// Flat track slider used by the player popups (volume, danmaku settings).
/// Horizontal fills from the left, vertical fills from the bottom.
/// </summary>
public sealed partial class PlayerSlider : Grid
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(PlayerSlider), new PropertyMetadata(0.0, (d, _) => ((PlayerSlider)d).UpdateVisual()));

    private readonly Border _track = new();
    private readonly Border _fill = new();
    private readonly Ellipse _thumb = new();
    private bool _dragging;

    public PlayerSlider()
    {
        Background = new SolidColorBrush(Colors.Transparent);
        _track.IsHitTestVisible = false;
        _fill.IsHitTestVisible = false;
        _thumb.IsHitTestVisible = false;
        Children.Add(_track);
        Children.Add(_fill);
        Children.Add(_thumb);

        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCaptureLost += (_, _) => _dragging = false;
        SizeChanged += (_, _) => UpdateVisual();
        Loaded += (_, _) => ApplyStyle();
    }

    public event EventHandler<double>? ValueChanged;

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public double Minimum { get; set; }

    public double Maximum { get; set; } = 100;

    /// <summary>Number of discrete positions; 0 for continuous.</summary>
    public int Steps { get; set; }

    public Orientation Orientation { get; set; } = Orientation.Horizontal;

    public double TrackThickness { get; set; } = 6;

    public double ThumbSize { get; set; }

    public Brush TrackBrush { get; set; } = new SolidColorBrush(ColorHelper.FromArgb(0x33, 0xFF, 0xFF, 0xFF));

    public Brush FillBrush { get; set; } = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0xFF, 0x66, 0x99));

    public Brush ThumbBrush { get; set; } = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0xFF, 0x66, 0x99));

    private bool IsVertical => Orientation == Orientation.Vertical;

    private void ApplyStyle()
    {
        var radius = new CornerRadius(TrackThickness / 2);
        foreach (var bar in new[] { _track, _fill })
        {
            bar.CornerRadius = radius;
            if (IsVertical)
            {
                bar.Width = TrackThickness;
                bar.HorizontalAlignment = HorizontalAlignment.Center;
                bar.VerticalAlignment = VerticalAlignment.Bottom;
            }
            else
            {
                bar.Height = TrackThickness;
                bar.HorizontalAlignment = HorizontalAlignment.Left;
                bar.VerticalAlignment = VerticalAlignment.Center;
            }
        }
        _track.Background = TrackBrush;
        _fill.Background = FillBrush;
        _thumb.Fill = ThumbBrush;
        _thumb.Width = _thumb.Height = ThumbSize;
        _thumb.Visibility = ThumbSize > 0 ? Visibility.Visible : Visibility.Collapsed;
        _thumb.HorizontalAlignment = IsVertical ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        _thumb.VerticalAlignment = IsVertical ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        UpdateVisual();
    }

    private double Ratio => Maximum > Minimum ? Math.Clamp((Value - Minimum) / (Maximum - Minimum), 0, 1) : 0;

    private void UpdateVisual()
    {
        var length = IsVertical ? ActualHeight : ActualWidth;
        if (length <= 0)
        {
            return;
        }
        var filled = length * Ratio;
        if (IsVertical)
        {
            _track.Height = length;
            _fill.Height = filled;
            _thumb.Margin = new Thickness(0, 0, 0, Math.Clamp(filled - ThumbSize / 2, 0, Math.Max(0, length - ThumbSize)));
        }
        else
        {
            _track.Width = length;
            _fill.Width = filled;
            _thumb.Margin = new Thickness(Math.Clamp(filled - ThumbSize / 2, 0, Math.Max(0, length - ThumbSize)), 0, 0, 0);
        }
    }

    private void SetFromPointer(PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(this).Position;
        var length = IsVertical ? ActualHeight : ActualWidth;
        if (length <= 0)
        {
            return;
        }
        var ratio = Math.Clamp(IsVertical ? 1 - point.Y / length : point.X / length, 0, 1);
        if (Steps > 1)
        {
            ratio = Math.Round(ratio * (Steps - 1)) / (Steps - 1);
        }
        var value = Minimum + ratio * (Maximum - Minimum);
        if (Math.Abs(value - Value) > double.Epsilon)
        {
            Value = value;
            ValueChanged?.Invoke(this, value);
        }
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (CapturePointer(e.Pointer))
        {
            _dragging = true;
        }
        SetFromPointer(e);
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_dragging)
        {
            SetFromPointer(e);
        }
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        _dragging = false;
        ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }
}
