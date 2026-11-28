using System.Numerics;
using BiliNative.App.Controls;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;

namespace BiliNative.App.Player.Controls;

/// <summary>
/// Feedback on a toolbar button (like, coin, favorite): the icon is pressed in and bounces back with a slight tilt
/// while the new count rolls in; a like also sends out an expanding ring and a burst of short strokes. A held like
/// charges first: its icon swells and shakes while rings close around the coin and favorite icons. Everything
/// starts with the call. Runs on the compositor and never changes layout; bursts and rings are drawn over the
/// buttons' parent, so a button does not clip them.
/// </summary>
internal static class ToolbarActionEffect
{
    private static readonly TimeSpan BounceDuration = TimeSpan.FromMilliseconds(480);
    private static readonly TimeSpan CountDuration = TimeSpan.FromMilliseconds(240);
    private static readonly TimeSpan RingDuration = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan SparkDuration = TimeSpan.FromMilliseconds(450);
    private static readonly TimeSpan ReleaseDuration = TimeSpan.FromMilliseconds(160);
    private static readonly TimeSpan ShakePeriod = TimeSpan.FromMilliseconds(130);
    private static readonly TimeSpan ChargeCancelDuration = TimeSpan.FromMilliseconds(160);
    private static readonly TimeSpan ChargeFadeDuration = TimeSpan.FromMilliseconds(220);

    // Shares of the bounce at which the icon is fully pressed in and at its overshoot.
    private const float PressedAt = 0.15f;
    private const float OvershootAt = 0.55f;

    private const float PressedScale = 0.8f;
    private const float OvershootScale = 1.25f;
    private const float TiltDegrees = -12;
    private const float CountRise = 6;
    private const int SparkCount = 7;
    private const float BurstExtent = 22;

    // Charge: the like icon grows to ChargedScale while shaking; the rings are the 34x34 circles around the icons.
    private const float ChargedScale = 1.12f;
    private const float ShakeDegrees = 7;
    private const float ChargeRingRadius = 16;
    private const float ChargeRingThickness = 2;
    private const float ChargeRingExtent = 20;

    private static readonly Windows.UI.ViewManagement.UISettings SystemSettings = new();

    /// <param name="burst">Adds the ring and strokes around the icon.</param>
    /// <param name="pressed">The icon is already pressed in (<see cref="Press"/> or a charge): the bounce starts at its release.</param>
    /// <param name="delay">Holds the bounce and the burst back, to stagger several buttons.</param>
    public static void Play(Button button, bool burst, bool pressed = false, TimeSpan delay = default)
    {
        if (!SystemSettings.AnimationsEnabled || Find<BiliIcon>(button) is not { ActualWidth: > 0 } icon)
        {
            return;
        }
        var iconVisual = ElementCompositionPreview.GetElementVisual(icon);
        var compositor = iconVisual.Compositor;
        Bounce(compositor, iconVisual, icon, pressed, delay);
        if (Find<ContentPresenter>(button) is { } count)
        {
            RollIn(compositor, count);
        }
        if (burst && button.Parent is UIElement host)
        {
            Burst(compositor, host, CenterIn(icon, host), ThemeBrushes.GetColor(button, "BrandPinkBrush"), delay);
        }
    }

    /// <summary>Presses the icon in and holds it there until <see cref="Play"/> or <see cref="Release"/>.</summary>
    public static void Press(Button button)
    {
        if (!SystemSettings.AnimationsEnabled || Find<BiliIcon>(button) is not { ActualWidth: > 0 } icon)
        {
            return;
        }
        var visual = ElementCompositionPreview.GetElementVisual(icon);
        var compositor = visual.Compositor;
        Center(visual, icon);
        var scale = compositor.CreateVector3KeyFrameAnimation();
        scale.Duration = BounceDuration * PressedAt;
        scale.InsertKeyFrame(1, new Vector3(PressedScale, PressedScale, 1), compositor.CreateCubicBezierEasingFunction(new Vector2(0.4f, 0), new Vector2(0.6f, 1)));
        visual.StartAnimation("Scale", scale);
    }

    /// <summary>Lets a pressed or charging icon go back to rest without feedback.</summary>
    public static void Release(Button button)
    {
        if (Find<BiliIcon>(button) is not { ActualWidth: > 0 } icon)
        {
            return;
        }
        var visual = ElementCompositionPreview.GetElementVisual(icon);
        var compositor = visual.Compositor;
        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.8f), new Vector2(0.3f, 1));
        var scale = compositor.CreateVector3KeyFrameAnimation();
        scale.Duration = ReleaseDuration;
        scale.InsertKeyFrame(1, Vector3.One, ease);
        visual.StartAnimation("Scale", scale);
        var tilt = compositor.CreateScalarKeyFrameAnimation();
        tilt.Duration = ReleaseDuration;
        tilt.InsertKeyFrame(1, 0, ease);
        visual.StartAnimation("RotationAngleInDegrees", tilt);
    }

    /// <summary>
    /// The charge of a held like: its icon swells and shakes while a ring closes around the icon of each of
    /// <paramref name="targets"/> over <paramref name="duration"/>. Null when animations are off or nothing is laid out.
    /// </summary>
    public static Charge? StartCharge(Button like, IReadOnlyList<Button> targets, TimeSpan duration)
    {
        if (!SystemSettings.AnimationsEnabled
            || Find<BiliIcon>(like) is not { ActualWidth: > 0 } likeIcon
            || like.Parent is not UIElement host)
        {
            return null;
        }
        var likeVisual = ElementCompositionPreview.GetElementVisual(likeIcon);
        var compositor = likeVisual.Compositor;
        var linear = compositor.CreateLinearEasingFunction();
        Center(likeVisual, likeIcon);

        var swell = compositor.CreateVector3KeyFrameAnimation();
        swell.Duration = duration;
        swell.InsertKeyFrame(1, new Vector3(ChargedScale, ChargedScale, 1), linear);
        likeVisual.StartAnimation("Scale", swell);
        var shake = compositor.CreateScalarKeyFrameAnimation();
        shake.Duration = ShakePeriod;
        shake.IterationBehavior = AnimationIterationBehavior.Forever;
        shake.InsertKeyFrame(0, 0);
        shake.InsertKeyFrame(0.25f, -ShakeDegrees, linear);
        shake.InsertKeyFrame(0.75f, ShakeDegrees, linear);
        shake.InsertKeyFrame(1, 0, linear);
        likeVisual.StartAnimation("RotationAngleInDegrees", shake);

        var layer = LayerOf(compositor, host);
        var color = ThemeBrushes.GetColor(like, "BrandPinkBrush");
        var rings = new List<(ShapeVisual Surface, CompositionEllipseGeometry Geometry, CompositionSpriteShape Shape)>();
        foreach (var target in targets)
        {
            if (Find<BiliIcon>(target) is not { ActualWidth: > 0 } icon)
            {
                continue;
            }
            var center = CenterIn(icon, host);
            var surface = compositor.CreateShapeVisual();
            surface.Size = new Vector2(ChargeRingExtent * 2);
            surface.Offset = new Vector3(center.X - ChargeRingExtent, center.Y - ChargeRingExtent, 0);
            var geometry = compositor.CreateEllipseGeometry();
            geometry.Radius = new Vector2(ChargeRingRadius);
            geometry.TrimEnd = 0;
            var shape = compositor.CreateSpriteShape(geometry);
            shape.Offset = new Vector2(ChargeRingExtent);
            // The ring closes clockwise from the top.
            shape.RotationAngleInDegrees = -90;
            shape.StrokeBrush = compositor.CreateColorBrush(color);
            shape.StrokeThickness = ChargeRingThickness;
            shape.StrokeStartCap = CompositionStrokeCap.Round;
            shape.StrokeEndCap = CompositionStrokeCap.Round;
            surface.Shapes.Add(shape);
            layer.Children.InsertAtTop(surface);

            var fill = compositor.CreateScalarKeyFrameAnimation();
            fill.Duration = duration;
            fill.InsertKeyFrame(1, 1, linear);
            geometry.StartAnimation("TrimEnd", fill);
            rings.Add((surface, geometry, shape));
        }
        return new Charge(compositor, layer, rings, color);
    }

    /// <summary>The rings of a running charge.</summary>
    internal sealed class Charge
    {
        private readonly Compositor _compositor;
        private readonly ContainerVisual _layer;
        private readonly List<(ShapeVisual Surface, CompositionEllipseGeometry Geometry, CompositionSpriteShape Shape)> _rings;
        private readonly Windows.UI.Color _color;
        private bool _ended;

        internal Charge(
            Compositor compositor,
            ContainerVisual layer,
            List<(ShapeVisual Surface, CompositionEllipseGeometry Geometry, CompositionSpriteShape Shape)> rings,
            Windows.UI.Color color)
        {
            _compositor = compositor;
            _layer = layer;
            _rings = rings;
            _color = color;
        }

        /// <summary>The hold ended early: the rings run back to nothing.</summary>
        public void Cancel() => End(ring =>
        {
            var retract = _compositor.CreateScalarKeyFrameAnimation();
            retract.Duration = ChargeCancelDuration;
            retract.InsertKeyFrame(1, 0, _compositor.CreateCubicBezierEasingFunction(new Vector2(0.3f, 0), new Vector2(0.6f, 1)));
            ring.Geometry.StartAnimation("TrimEnd", retract);
        });

        /// <summary>The charge completed: the closed rings widen a little and fade under the bursts.</summary>
        public void Complete() => End(ring =>
        {
            var ease = _compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.7f), new Vector2(0.3f, 1));
            ring.Geometry.StopAnimation("TrimEnd");
            ring.Geometry.TrimEnd = 1;
            var widen = _compositor.CreateVector2KeyFrameAnimation();
            widen.Duration = ChargeFadeDuration;
            widen.InsertKeyFrame(1, new Vector2(ChargeRingRadius + 2), ease);
            ring.Geometry.StartAnimation("Radius", widen);
            var fade = _compositor.CreateColorKeyFrameAnimation();
            fade.Duration = ChargeFadeDuration;
            fade.InsertKeyFrame(1, Windows.UI.Color.FromArgb(0, _color.R, _color.G, _color.B), ease);
            ring.Shape.StrokeBrush.StartAnimation("Color", fade);
        });

        private void End(Action<(ShapeVisual Surface, CompositionEllipseGeometry Geometry, CompositionSpriteShape Shape)> animate)
        {
            if (_ended)
            {
                return;
            }
            _ended = true;
            var batch = _compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            foreach (var ring in _rings)
            {
                animate(ring);
            }
            batch.End();
            batch.Completed += (_, _) =>
            {
                foreach (var ring in _rings)
                {
                    _layer.Children.Remove(ring.Surface);
                    ring.Surface.Dispose();
                }
            };
        }
    }

    private static void Center(Visual visual, FrameworkElement icon)
        => visual.CenterPoint = new Vector3((float)icon.ActualWidth / 2, (float)icon.ActualHeight / 2, 0);

    private static Vector2 CenterIn(FrameworkElement icon, UIElement host)
    {
        var center = icon.TransformToVisual(host).TransformPoint(new Windows.Foundation.Point(icon.ActualWidth / 2, icon.ActualHeight / 2));
        return new Vector2((float)center.X, (float)center.Y);
    }

    /// <summary>The layer over the toolbar that bursts and rings are drawn in.</summary>
    private static ContainerVisual LayerOf(Compositor compositor, UIElement host)
    {
        if (ElementCompositionPreview.GetElementChildVisual(host) is not ContainerVisual layer)
        {
            layer = compositor.CreateContainerVisual();
            ElementCompositionPreview.SetElementChildVisual(host, layer);
        }
        return layer;
    }

    /// <summary>
    /// Both animations start from where the icon is, so a bounce takes over smoothly from a press, a charge or an
    /// earlier bounce.
    /// </summary>
    private static void Bounce(Compositor compositor, Visual visual, FrameworkElement icon, bool pressed, TimeSpan delay)
    {
        Center(visual, icon);
        var press = compositor.CreateCubicBezierEasingFunction(new Vector2(0.4f, 0), new Vector2(0.6f, 1));
        var release = compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.8f), new Vector2(0.3f, 1));
        var settle = compositor.CreateCubicBezierEasingFunction(new Vector2(0.4f, 0), new Vector2(0.2f, 1));
        // An icon that is pressed in already skips the press share of the bounce.
        var duration = pressed ? BounceDuration * (1 - PressedAt) : BounceDuration;
        var overshootAt = pressed ? (OvershootAt - PressedAt) / (1 - PressedAt) : OvershootAt;

        var scale = compositor.CreateVector3KeyFrameAnimation();
        scale.Duration = duration;
        scale.DelayTime = delay;
        if (!pressed)
        {
            scale.InsertKeyFrame(PressedAt, new Vector3(PressedScale, PressedScale, 1), press);
        }
        scale.InsertKeyFrame(overshootAt, new Vector3(OvershootScale, OvershootScale, 1), release);
        scale.InsertKeyFrame(1, Vector3.One, settle);
        visual.StartAnimation("Scale", scale);

        var tilt = compositor.CreateScalarKeyFrameAnimation();
        tilt.Duration = duration;
        tilt.DelayTime = delay;
        if (!pressed)
        {
            tilt.InsertKeyFrame(PressedAt, 0, press);
        }
        tilt.InsertKeyFrame(overshootAt, TiltDegrees, release);
        tilt.InsertKeyFrame(1, 0, settle);
        visual.StartAnimation("RotationAngleInDegrees", tilt);
    }

    /// <summary>The count, already showing its new value, rises into place while fading in.</summary>
    private static void RollIn(Compositor compositor, UIElement count)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(count, true);
        var visual = ElementCompositionPreview.GetElementVisual(count);
        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.8f), new Vector2(0.3f, 1));

        var rise = compositor.CreateVector3KeyFrameAnimation();
        rise.Duration = CountDuration;
        rise.InsertKeyFrame(0, new Vector3(0, CountRise, 0));
        rise.InsertKeyFrame(1, Vector3.Zero, ease);
        visual.StartAnimation("Translation", rise);

        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.Duration = CountDuration;
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, 1, ease);
        visual.StartAnimation("Opacity", fade);
    }

    private static void Burst(Compositor compositor, UIElement host, Vector2 center, Windows.UI.Color color, TimeSpan delay)
    {
        var layer = LayerOf(compositor, host);
        var surface = compositor.CreateShapeVisual();
        surface.Size = new Vector2(BurstExtent * 2);
        surface.Offset = new Vector3(center.X - BurstExtent, center.Y - BurstExtent, 0);
        if (delay > TimeSpan.Zero)
        {
            // Hidden until its animations start: before that the shapes sit at their unanimated defaults.
            surface.Opacity = 0;
            var show = compositor.CreateScalarKeyFrameAnimation();
            show.Duration = TimeSpan.FromMilliseconds(1);
            show.DelayTime = delay;
            show.InsertKeyFrame(0, 1);
            show.InsertKeyFrame(1, 1);
            surface.StartAnimation("Opacity", show);
        }
        var brush = compositor.CreateColorBrush(color);
        var linear = compositor.CreateLinearEasingFunction();
        var decelerate = compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.7f), new Vector2(0.3f, 1));

        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

        // Ring: grows from the icon's edge while thinning and fading.
        var ringGeometry = compositor.CreateEllipseGeometry();
        var ring = compositor.CreateSpriteShape(ringGeometry);
        ring.Offset = new Vector2(BurstExtent);
        ring.StrokeBrush = compositor.CreateColorBrush(color);
        var radius = compositor.CreateVector2KeyFrameAnimation();
        radius.InsertKeyFrame(0, new Vector2(8));
        radius.InsertKeyFrame(1, new Vector2(19), decelerate);
        Start(ringGeometry, "Radius", radius, RingDuration);
        var thickness = compositor.CreateScalarKeyFrameAnimation();
        thickness.InsertKeyFrame(0, 3);
        thickness.InsertKeyFrame(1, 0.5f, decelerate);
        Start(ring, "StrokeThickness", thickness, RingDuration);
        Start(ring.StrokeBrush, "Color", FadeOut(color, holdUntil: 0.3f), RingDuration);
        surface.Shapes.Add(ring);

        // Strokes: fly outwards, the tail catching up with the head until nothing is left.
        var sparks = compositor.CreateContainerShape();
        sparks.Offset = new Vector2(BurstExtent);
        for (var i = 0; i < SparkCount; i++)
        {
            var line = compositor.CreateLineGeometry();
            var spark = compositor.CreateSpriteShape(line);
            spark.StrokeBrush = brush;
            spark.StrokeThickness = 2;
            spark.StrokeStartCap = CompositionStrokeCap.Round;
            spark.StrokeEndCap = CompositionStrokeCap.Round;
            // Starts straight up; the odd count keeps the burst from looking like a cross.
            spark.RotationAngleInDegrees = -90 + i * 360f / SparkCount;

            var tail = compositor.CreateVector2KeyFrameAnimation();
            tail.InsertKeyFrame(0, new Vector2(11, 0));
            tail.InsertKeyFrame(0.5f, new Vector2(14, 0), decelerate);
            tail.InsertKeyFrame(1, new Vector2(BurstExtent - 2, 0), linear);
            Start(line, "Start", tail, SparkDuration);
            var head = compositor.CreateVector2KeyFrameAnimation();
            head.InsertKeyFrame(0, new Vector2(11, 0));
            head.InsertKeyFrame(0.5f, new Vector2(BurstExtent - 3, 0), decelerate);
            head.InsertKeyFrame(1, new Vector2(BurstExtent - 2, 0), linear);
            Start(line, "End", head, SparkDuration);
            sparks.Shapes.Add(spark);
        }
        Start(brush, "Color", FadeOut(color, holdUntil: 0.6f), SparkDuration);
        surface.Shapes.Add(sparks);

        layer.Children.InsertAtTop(surface);
        batch.End();
        batch.Completed += (_, _) =>
        {
            layer.Children.Remove(surface);
            surface.Dispose();
        };

        // Opaque until holdUntil, then fading to transparent.
        ColorKeyFrameAnimation FadeOut(Windows.UI.Color opaque, float holdUntil)
        {
            var transparent = Windows.UI.Color.FromArgb(0, opaque.R, opaque.G, opaque.B);
            var fade = compositor.CreateColorKeyFrameAnimation();
            fade.InsertKeyFrame(0, opaque);
            fade.InsertKeyFrame(holdUntil, opaque, linear);
            fade.InsertKeyFrame(1, transparent, linear);
            return fade;
        }

        void Start(CompositionObject target, string property, KeyFrameAnimation animation, TimeSpan duration)
        {
            animation.Duration = duration;
            animation.DelayTime = delay;
            target.StartAnimation(property, animation);
        }
    }

    private static T? Find<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                return match;
            }
            // An icon's own template is not searched: the count presenter is the button's, not the icon's.
            if (child is not BiliIcon && Find<T>(child) is { } nested)
            {
                return nested;
            }
        }
        return null;
    }
}
