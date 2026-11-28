using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace BiliNative.App.Player.Controls;

/// <summary>
/// Art of a 投币 choice: one or two silver coins that come to rest tilted in mid-air, in the same pose as the
/// toolbar coin icon. Selecting the choice drops them in, tumbling; hovering keeps them floating and turning.
/// </summary>
public sealed partial class CoinTumble : UserControl
{
    // Capital B on a coin of radius 100, centred on the coin
    private const string LetterB =
        "M 22.9 -3 L 25.9 -7.1 L 27.6 -10.8 L 28.9 -14.6 L 29.7 -18.5 L 30 -22.6 L 29.7 -26.6 L 28.9 -30.5 L 27.6 -34.3 " +
        "L 25.9 -38 L 23.6 -41.3 L 21 -44.3 L 17.9 -47 L 14.6 -49.2 L 11 -51 L 7.1 -52.3 L 3.2 -53.1 L -0.5 -53.4 L -34.4 -53.4 " +
        "L -34.4 53.4 L 2.8 53.4 L 6.6 53.1 L 10.7 52.3 L 14.7 50.9 L 18.4 49.1 L 21.9 46.8 L 25 44 L 27.8 40.9 L 30.1 37.4 " +
        "L 32 33.7 L 33.3 29.7 L 34.1 25.6 L 34.4 21.5 L 34.1 17.3 L 33.3 13.2 L 32 9.2 L 30.1 5.5 L 27.8 2 L 25 -1.1 Z " +
        "M -15.7 -10.5 L -15.7 -34.7 L 0.7 -34.5 L 2.3 -34.2 L 5.2 -33 L 6.5 -32.1 L 8.7 -29.9 L 9.6 -28.6 L 10.8 -25.7 " +
        "L 11.2 -22.6 L 11.1 -21 L 10.3 -17.9 L 9.6 -16.5 L 7.7 -14 L 6.5 -13 L 3.8 -11.4 L 0.8 -10.6 Z " +
        "M -15.7 8.3 L 4.2 8.4 L 7.5 9.3 L 10.5 11 L 12.9 13.4 L 14.6 16.4 L 15.5 19.7 L 15.5 23.2 L 14.6 26.5 L 13.9 28 " +
        "L 12.9 29.5 L 10.5 31.9 L 7.5 33.6 L 5.9 34.2 L 2.2 34.7 L -15.7 34.7 Z";

    private const double DropMs = 820;

    private static readonly Color FaceColor = Color.FromArgb(0xFF, 0xDD, 0xE2, 0xE9);
    private static readonly Color EdgeColor = Color.FromArgb(0xFF, 0xA3, 0xAC, 0xB8);
    private static readonly Color EdgeDarkColor = Color.FromArgb(0xFF, 0x8A, 0x94, 0xA1);
    private static readonly Color MarkColor = Color.FromArgb(0xFF, 0xA9, 0xB1, 0xBC);
    private static readonly Color MarkDarkColor = Color.FromArgb(0xFF, 0x8E, 0x97, 0xA3);

    /// <summary>Resting pose of one coin and how it tumbles in: drift and spin are what it still has to cover at the start.</summary>
    private sealed record Pose(double X, double Y, double R, double Rot, double Flip, double Depth, double DelayMs, double Turns, double Drift, double Spin);

    // Back coin upper right, front coin lower left, as in the toolbar icon
    private static readonly Pose[] OnePose = [new(56, 92, 40, -24, Math.Acos(0.72), 4.6, 0, 2, 10, 40)];
    private static readonly Pose[] TwoPose =
    [
        new(70, 70, 32, 30, Math.Acos(0.68), 3.6, 0, 2.5, 10, 40),
        new(46, 108, 37, -24, Math.Acos(0.72), 4.4, 110, 2, -8, -50),
    ];

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<CoinVisual> _coins = [];
    private Pose[] _poses = OnePose;
    private int _count = 1;
    private double? _dropStart;
    private double _hover;
    private double _hoverTarget;
    private double _lastFrame;
    private bool _rendering;

    public CoinTumble()
    {
        InitializeComponent();
        Build();
        Unloaded += (_, _) => Stop();
    }

    /// <summary>How many coins to show: 1 or 2.</summary>
    public int Coins
    {
        get => _count;
        set
        {
            _count = value == 2 ? 2 : 1;
            _poses = _count == 2 ? TwoPose : OnePose;
            Build();
        }
    }

    /// <summary>Selection feedback: the coins drop in from above, tumbling, and settle in their resting pose.</summary>
    public void Play()
    {
        _dropStart = _clock.Elapsed.TotalMilliseconds;
        Start();
    }

    /// <summary>While hovered the coins lift a little and keep turning in mid-air.</summary>
    public void SetHover(bool hovered)
    {
        _hoverTarget = hovered ? 1 : 0;
        Start();
    }

    /// <summary>Back to the resting pose at once, for when the dialog is hidden.</summary>
    public void Reset()
    {
        _dropStart = null;
        _hover = _hoverTarget = 0;
        Stop();
        Render(_clock.Elapsed.TotalMilliseconds);
    }

    private void Build()
    {
        foreach (var coin in _coins)
        {
            Stage.Children.Remove(coin.Root);
        }
        _coins.Clear();
        foreach (var pose in _poses)
        {
            var coin = new CoinVisual(pose.R);
            _coins.Add(coin);
            Stage.Children.Add(coin.Root);
        }
        Canvas.SetLeft(GroundShadow, (_count == 1 ? 56 : 52) - GroundShadow.Width / 2);
        Render(_clock.Elapsed.TotalMilliseconds);
    }

    private void Start()
    {
        if (!_rendering)
        {
            _rendering = true;
            _lastFrame = _clock.Elapsed.TotalMilliseconds;
            CompositionTarget.Rendering += OnRendering;
        }
    }

    private void Stop()
    {
        if (_rendering)
        {
            _rendering = false;
            CompositionTarget.Rendering -= OnRendering;
        }
    }

    private void OnRendering(object? sender, object e)
    {
        var now = _clock.Elapsed.TotalMilliseconds;
        var dt = now - _lastFrame;
        _lastFrame = now;
        _hover += (_hoverTarget - _hover) * Math.Min(dt / 140, 1);
        if (Math.Abs(_hoverTarget - _hover) < 0.002)
        {
            _hover = _hoverTarget;
        }

        var dropping = Render(now);
        if (!dropping)
        {
            _dropStart = null;
        }
        if (!dropping && _hover == 0 && _hoverTarget == 0)
        {
            Stop();
        }
    }

    /// <summary>Lays the coins out for the given time; returns whether a drop is still running.</summary>
    private bool Render(double now)
    {
        var dropping = false;
        var s = now / 1000;
        for (var i = 0; i < _coins.Count; i++)
        {
            var p = _poses[i];
            var t = _dropStart is { } start ? Math.Clamp((now - start - p.DelayMs) / DropMs, 0, 1) : 1;
            if (t < 1)
            {
                dropping = true;
            }
            var b = Bounce(t);
            var left = 1 - EaseOut(t);
            var phase = i * 1.7;
            _coins[i].Update(
                p.X + (1 - b) * p.Drift,
                -p.R * 1.4 + (p.Y + p.R * 1.4) * b - _hover * (7 + 2.2 * Math.Sin(s * 3.2 + phase)),
                p.Rot + left * p.Spin + _hover * 5 * Math.Sin(s * 2.1 + phase),
                p.Flip + left * p.Turns * 2 * Math.PI + _hover * 0.32 * Math.Sin(s * 2.6 + phase),
                p.Depth);
        }

        var landed = _dropStart is { } dropStart ? EaseOut(Math.Clamp((now - dropStart) / DropMs, 0, 1)) : 1;
        GroundShadow.Opacity = 0.08 * landed * (1 - 0.45 * _hover);
        ShadowScale.ScaleX = 1 - 0.18 * _hover;
        return dropping;
    }

    private static double EaseOut(double t) => 1 - Math.Pow(1 - t, 3);

    /// <summary>Falls in, overshoots the resting point slightly and settles.</summary>
    private static double Bounce(double t) => t < 0.72
        ? EaseOut(t / 0.72) * 1.04
        : 1.04 - 0.04 * Math.Sin((t - 0.72) / 0.28 * Math.PI / 2);

    /// <summary>
    /// One coin seen at a tilt: the face is squashed by cos(flip), and the strip of its edge shows on the side it
    /// turns towards. The B side faces the viewer while cos(flip) is positive, the star side otherwise.
    /// </summary>
    private sealed class CoinVisual
    {
        private readonly double _r;
        private readonly CompositeTransform _transform = new();
        private readonly Ellipse _edgeEnd;
        private readonly Rectangle _edgeBand;
        private readonly ScaleTransform _faceScale = new();
        private readonly Canvas _front;
        private readonly Canvas _back;

        public CoinVisual(double r)
        {
            _r = r;
            Root = new Canvas { RenderTransform = _transform };
            _edgeEnd = new Ellipse { Width = 2 * r, Fill = new SolidColorBrush(EdgeDarkColor) };
            _edgeBand = new Rectangle { Width = 2 * r, Fill = new SolidColorBrush(EdgeColor) };
            Canvas.SetLeft(_edgeEnd, -r);
            Canvas.SetLeft(_edgeBand, -r);
            _front = Side(r, front: true);
            _back = Side(r, front: false);
            var face = new Canvas { RenderTransform = _faceScale };
            face.Children.Add(_front);
            face.Children.Add(_back);
            Root.Children.Add(_edgeEnd);
            Root.Children.Add(_edgeBand);
            Root.Children.Add(face);
        }

        public Canvas Root { get; }

        public void Update(double x, double y, double rotation, double flip, double depth)
        {
            var k = Math.Cos(flip);
            var ry = Math.Max(Math.Abs(k) * _r, 0.6);
            var offset = depth * Math.Sin(flip);
            _transform.TranslateX = x;
            _transform.TranslateY = y;
            _transform.Rotation = rotation;
            _edgeEnd.Height = 2 * ry;
            Canvas.SetTop(_edgeEnd, offset - ry);
            _edgeBand.Height = Math.Abs(offset);
            Canvas.SetTop(_edgeBand, Math.Min(0, offset));
            _faceScale.ScaleY = Math.Max(Math.Abs(k), 0.02);
            _front.Visibility = k >= 0 ? Visibility.Visible : Visibility.Collapsed;
            _back.Visibility = k >= 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>Raised rim, beaded ring and the B (or a star on the reverse), with a soft sheen.</summary>
        private static Canvas Side(double r, bool front)
        {
            var side = new Canvas();
            var mark = new SolidColorBrush(MarkColor);
            side.Children.Add(Circle(r, new SolidColorBrush(FaceColor), new SolidColorBrush(EdgeColor), r * 0.035));
            // XAML strokes sit inside the bounds, so the groove's outer edge is at 0.885r to centre it on 0.86r
            side.Children.Add(Circle(r * 0.885, null, mark, r * 0.05));
            for (var i = 0; i < 30; i++)
            {
                var a = 2 * Math.PI * i / 30;
                var bead = Circle(r * 0.03, mark, null, 0);
                Canvas.SetLeft(bead, Math.Cos(a) * r * 0.74 - r * 0.03);
                Canvas.SetTop(bead, Math.Sin(a) * r * 0.74 - r * 0.03);
                side.Children.Add(bead);
            }

            if (front)
            {
                side.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
                {
                    Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), LetterB),
                    Fill = new SolidColorBrush(MarkDarkColor),
                    RenderTransform = new ScaleTransform { ScaleX = r / 100, ScaleY = r / 100 },
                });
            }
            else
            {
                var star = new Polygon { Fill = mark };
                for (var i = 0; i < 10; i++)
                {
                    var radius = i % 2 == 1 ? r * 0.16 : r * 0.38;
                    var a = -Math.PI / 2 + Math.PI * i / 5;
                    star.Points.Add(new Point(Math.Cos(a) * radius, Math.Sin(a) * radius));
                }
                side.Children.Add(star);
            }

            var sheen = new Ellipse
            {
                Width = r * 0.68,
                Height = r * 0.32,
                Fill = new SolidColorBrush(Colors.White),
                Opacity = 0.35,
                // Rotated about the coin's centre, which sits at (0.66r, 0.56r) from the sheen's top left
                RenderTransform = new RotateTransform { Angle = -35, CenterX = r * 0.66, CenterY = r * 0.56 },
            };
            Canvas.SetLeft(sheen, -r * 0.66);
            Canvas.SetTop(sheen, -r * 0.56);
            side.Children.Add(sheen);
            return side;
        }

        /// <summary>A circle of the given radius centred on the coin (the caller moves beads off centre).</summary>
        private static Ellipse Circle(double radius, Brush? fill, Brush? stroke, double thickness)
        {
            var circle = new Ellipse { Width = 2 * radius, Height = 2 * radius, Fill = fill, Stroke = stroke, StrokeThickness = thickness };
            Canvas.SetLeft(circle, -radius);
            Canvas.SetTop(circle, -radius);
            return circle;
        }
    }
}
