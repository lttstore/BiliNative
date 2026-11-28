using BiliNative.Network.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace BiliNative.App.Player.Controls;

/// <summary>
/// Seek bar of the control bar: 4px track, 10px hit area, hover growth, thumb, pointer indicator and time label. A
/// video with chapters has its track cut at their boundaries, and the title of the chapter under the pointer shows
/// above the time.
/// </summary>
public sealed partial class PlayerProgressBar : UserControl
{
    private double _duration;
    private bool _hovered;
    private bool _dragging;
    private bool _compact;

    /// <summary>Gap between two pieces of a track cut into chapters.</summary>
    private const double SegmentGap = 2;

    /// <summary>How much taller than the rest the piece under the pointer is.</summary>
    private const double HoveredSegmentScale = 1.4;

    private IReadOnlyList<VideoChapter> _chapters = [];
    private readonly List<Segment> _segments = [];
    private double _segmentsDuration;
    private double _buffered;
    private int _hoveredSegment = -1;

    /// <summary>One piece of a track cut into chapters; a stretch no chapter covers has no title.</summary>
    private sealed record Segment(
        double Start, double End, string? Title, ScaleTransform Grow, ScaleTransform Buffered, ScaleTransform Played);

    public PlayerProgressBar()
    {
        InitializeComponent();
        SizeChanged += (_, _) => UpdateThumb();
    }

    /// <summary>Raised with the target time in seconds when the user clicks or finishes dragging.</summary>
    public event EventHandler<double>? SeekRequested;

    /// <summary>True while hovered or dragged; the control bar stays visible meanwhile.</summary>
    public bool IsActive => _hovered || _dragging;

    /// <summary>Mini layout: the track is 2px high until hovered.</summary>
    public bool IsCompact
    {
        get => _compact;
        set
        {
            _compact = value;
            UpdateTrackHeight();
        }
    }

    public void Update(double position, double duration, double buffered)
    {
        _duration = duration;
        _buffered = buffered;
        if (!_dragging)
        {
            PlayedScale.ScaleX = Ratio(position);
        }
        BufferedScale.ScaleX = Ratio(buffered);
        if (Math.Abs(duration - _segmentsDuration) > 0.5)
        {
            BuildSegments();
        }
        FillSegments();
        UpdateThumb();
    }

    /// <summary>The chapters of the video on the bar, by start time; fewer than two leave the track in one piece.</summary>
    public void SetChapters(IReadOnlyList<VideoChapter> chapters)
    {
        if (!ReferenceEquals(_chapters, chapters))
        {
            _chapters = chapters;
            BuildSegments();
            FillSegments();
        }
    }

    /// <summary>Cuts the track into one piece per chapter, each as wide as its share of the duration.</summary>
    private void BuildSegments()
    {
        _segmentsDuration = _duration;
        _segments.Clear();
        _hoveredSegment = -1;
        Segments.Children.Clear();
        Segments.ColumnDefinitions.Clear();
        ChapterLabel.Visibility = Visibility.Collapsed;

        var spans = new List<(double Start, double End, string? Title)>();
        if (_chapters.Count >= 2 && _duration > 0)
        {
            double cursor = 0;
            foreach (var chapter in _chapters)
            {
                var end = Math.Min(chapter.EndSeconds, _duration);
                if (chapter.StartSeconds >= end)
                {
                    break;
                }
                if (chapter.StartSeconds - cursor > 0.5)
                {
                    spans.Add((cursor, chapter.StartSeconds, null));
                }
                spans.Add((chapter.StartSeconds, end, chapter.Title));
                cursor = end;
            }
            // The last chapter usually ends a moment before the stream does; it takes what is left.
            if (spans.Count > 0 && _duration - cursor > 0)
            {
                if (_duration - cursor <= 1.5)
                {
                    spans[^1] = spans[^1] with { End = _duration };
                }
                else
                {
                    spans.Add((cursor, _duration, null));
                }
            }
        }

        var cut = spans.Count >= 2;
        Whole.Visibility = cut ? Visibility.Collapsed : Visibility.Visible;
        Segments.Visibility = cut ? Visibility.Visible : Visibility.Collapsed;
        if (!cut)
        {
            return;
        }
        for (var i = 0; i < spans.Count; i++)
        {
            var (start, end, title) = spans[i];
            Segments.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(end - start, GridUnitType.Star) });
            var grow = new ScaleTransform();
            var buffered = new ScaleTransform { ScaleX = 0 };
            var played = new ScaleTransform { ScaleX = 0 };
            var piece = new Grid
            {
                Margin = new Thickness(0, 0, i < spans.Count - 1 ? SegmentGap : 0, 0),
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                RenderTransform = grow,
            };
            piece.Children.Add(SegmentBar(0x33, 0xFF, 0xFF, 0xFF, null));
            piece.Children.Add(SegmentBar(0x4D, 0xFF, 0xFF, 0xFF, buffered));
            piece.Children.Add(SegmentBar(0xFF, 0xFF, 0x66, 0x99, played));
            Grid.SetColumn(piece, i);
            Segments.Children.Add(piece);
            _segments.Add(new Segment(start, end, title, grow, buffered, played));
        }
    }

    private static Border SegmentBar(byte a, byte r, byte g, byte b, ScaleTransform? fill) => new()
    {
        Background = new SolidColorBrush(Windows.UI.Color.FromArgb(a, r, g, b)),
        CornerRadius = new CornerRadius(1.5),
        RenderTransformOrigin = new Windows.Foundation.Point(0, 0.5),
        RenderTransform = fill,
    };

    /// <summary>Fills each piece up to the play position and the buffered position.</summary>
    private void FillSegments()
    {
        if (_segments.Count == 0)
        {
            return;
        }
        var position = PlayedScale.ScaleX * _duration;
        foreach (var segment in _segments)
        {
            var length = segment.End - segment.Start;
            segment.Played.ScaleX = Math.Clamp((position - segment.Start) / length, 0, 1);
            segment.Buffered.ScaleX = Math.Clamp((_buffered - segment.Start) / length, 0, 1);
        }
    }

    /// <summary>Makes the piece at <paramref name="seconds"/> taller than the rest and shows its title; -1 for none.</summary>
    private void HoverSegment(double seconds)
    {
        var index = seconds < 0 ? -1 : _segments.FindIndex(s => seconds >= s.Start && seconds < s.End);
        if (index < 0 && seconds >= 0 && _segments.Count > 0 && seconds >= _segments[^1].End)
        {
            index = _segments.Count - 1;
        }
        if (index != _hoveredSegment)
        {
            if (_hoveredSegment >= 0 && _hoveredSegment < _segments.Count)
            {
                _segments[_hoveredSegment].Grow.ScaleY = 1;
            }
            if (index >= 0)
            {
                _segments[index].Grow.ScaleY = HoveredSegmentScale;
            }
            _hoveredSegment = index;
        }
        var title = index >= 0 ? _segments[index].Title : null;
        ChapterText.Text = title ?? string.Empty;
        ChapterLabel.Visibility = string.IsNullOrEmpty(title) ? Visibility.Collapsed : Visibility.Visible;
    }

    private double Ratio(double seconds) => _duration > 0 ? Math.Clamp(seconds / _duration, 0, 1) : 0;

    private void UpdateThumb()
    {
        Canvas.SetLeft(Thumb, PlayedScale.ScaleX * ActualWidth - Thumb.Width / 2);
    }

    private void UpdateTrackHeight()
    {
        Track.Height = _compact && !IsActive ? 2 : 4;
    }

    private void SetHover(bool hovered)
    {
        _hovered = hovered;
        var active = IsActive;
        Animate(TrackScale, "ScaleY", active ? 1.5 : 1, 0.1);
        Animate(ThumbScale, "ScaleX", active ? 1 : 0, 0.2);
        Animate(ThumbScale, "ScaleY", active ? 1 : 0, 0.2);
        MoveIndicator.Visibility = hovered ? Visibility.Visible : Visibility.Collapsed;
        PreviewLabel.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (!active)
        {
            HoverSegment(-1);
        }
        UpdateTrackHeight();
    }

    private static void Animate(DependencyObject target, string property, double to, double seconds)
    {
        var animation = new DoubleAnimation
        {
            To = to,
            Duration = TimeSpan.FromSeconds(seconds),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        storyboard.Begin();
    }

    private double PointerRatio(PointerRoutedEventArgs e)
        => ActualWidth > 0 ? Math.Clamp(e.GetCurrentPoint(this).Position.X / ActualWidth, 0, 1) : 0;

    private void ShowPointer(double ratio)
    {
        var x = ratio * ActualWidth;
        Canvas.SetLeft(MoveIndicator, x - MoveIndicator.Width / 2);
        Canvas.SetLeft(DragCursor, x - DragCursor.Width / 2);
        PreviewText.Text = PlayerFormat.Time(ratio * _duration);
        PreviewLabel.UpdateLayout();
        var labelWidth = PreviewLabel.ActualWidth;
        Canvas.SetLeft(PreviewLabel, Math.Clamp(x - labelWidth / 2, 0, Math.Max(0, ActualWidth - labelWidth)));
        HoverSegment(ratio * _duration);
        if (ChapterLabel.Visibility == Visibility.Visible)
        {
            ChapterLabel.UpdateLayout();
            var chapterWidth = ChapterLabel.ActualWidth;
            Canvas.SetLeft(ChapterLabel, Math.Clamp(x - chapterWidth / 2, 0, Math.Max(0, ActualWidth - chapterWidth)));
        }
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        SetHover(true);
        ShowPointer(PointerRatio(e));
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging)
        {
            SetHover(false);
        }
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var ratio = PointerRatio(e);
        ShowPointer(ratio);
        if (_dragging)
        {
            PlayedScale.ScaleX = ratio;
            FillSegments();
            UpdateThumb();
        }
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || _duration <= 0)
        {
            return;
        }
        _dragging = HitArea.CapturePointer(e.Pointer);
        DragCursor.Visibility = Visibility.Visible;
        var ratio = PointerRatio(e);
        PlayedScale.ScaleX = ratio;
        FillSegments();
        ShowPointer(ratio);
        UpdateThumb();
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }
        _dragging = false;
        HitArea.ReleasePointerCapture(e.Pointer);
        DragCursor.Visibility = Visibility.Collapsed;
        var ratio = PointerRatio(e);
        SeekRequested?.Invoke(this, ratio * _duration);
        var pointer = e.GetCurrentPoint(this).Position;
        if (pointer.Y < 0 || pointer.Y > ActualHeight || pointer.X < 0 || pointer.X > ActualWidth)
        {
            SetHover(false);
        }
        e.Handled = true;
    }
}
