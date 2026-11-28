using System.Numerics;
using BiliNative.App.Services;
using BiliNative.Subtitles;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace BiliNative.App.Player.Subtitles;

/// <summary>
/// Draws subtitle lines over the video, inside the picture as mpv fits it into this layer (letterbox bars excluded),
/// sized from the picture height so they scale with the window and fullscreen. While the control bar is shown the
/// lines move up to clear it. A short status line can be shown in the same place when no subtitle is on screen.
/// Not hit-testable; the layer sits above the danmaku and below the controls.
/// </summary>
internal sealed partial class SubtitleLayer : Grid
{
    /// <summary>Space the control bar (progress bar and buttons) takes at the bottom of the video while it is shown.</summary>
    private const double ControlBarClearance = 76;

    private const double MinFontSize = 12;
    private const double MaxFontSize = 72;

    /// <summary>The translation line is a little smaller than the original.</summary>
    private const double TranslationScale = 0.85;

    private readonly StackPanel _stack = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Spacing = 4 };
    private readonly LineView _original = new();
    private readonly LineView _translation = new();
    private readonly LineView _status = new();
    private readonly DispatcherQueueTimer _statusTimer;
    private SizeInt32? _videoSize;
    private bool _controlsVisible = true;
    private string _displayMode = SubtitleSettings.DisplayBilingual;
    private double _fontFactor = 0.05;
    private double _positionFactor = 0.06;
    private bool _box;
    private IReadOnlyList<SubtitleLine> _lines = [];

    public SubtitleLayer()
    {
        IsHitTestVisible = false;
        _stack.Children.Add(_original.Root);
        _stack.Children.Add(_translation.Root);
        _stack.Children.Add(_status.Root);
        _status.Text.Opacity = 0.85;
        Children.Add(_stack);
        _statusTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _statusTimer.IsRepeating = false;
        _statusTimer.Tick += (_, _) => HideStatus();
        SizeChanged += (_, _) => Place();
        Apply(SubtitleServices.Settings);
        Show([]);
        HideStatus();
    }

    /// <summary>Size of the picture in its own pixels; null while there is none (the layer then uses its whole area).</summary>
    public SizeInt32? VideoSize
    {
        get => _videoSize;
        set
        {
            _videoSize = value;
            Place();
        }
    }

    public bool ControlsVisible
    {
        get => _controlsVisible;
        set
        {
            _controlsVisible = value;
            Place();
        }
    }

    /// <summary>Takes the size, position, background and display mode from the settings.</summary>
    public void Apply(SubtitleSettings settings)
    {
        _fontFactor = settings.FontSize switch
        {
            "small" => 0.04,
            "large" => 0.06,
            "xlarge" => 0.072,
            _ => 0.05,
        };
        _positionFactor = settings.Position switch
        {
            "middle" => 0.12,
            "high" => 0.2,
            _ => 0.06,
        };
        _box = settings.Background == "box";
        _displayMode = settings.TranslationEnabled ? settings.DisplayMode : SubtitleSettings.DisplayOriginal;
        foreach (var view in new[] { _original, _translation, _status })
        {
            view.SetBox(_box);
        }

        Show(_lines);
        Place();
    }

    /// <summary>Shows the lines on screen now; an empty list clears them.</summary>
    public void Show(IReadOnlyList<SubtitleLine> lines)
    {
        _lines = lines;
        var original = string.Join("\n", lines.Select(l => l.Original));
        var translated = lines.All(l => l.Translation is not null) ? string.Join("\n", lines.Select(l => l.Translation)) : null;
        string? first = null, second = null;
        switch (_displayMode)
        {
            case SubtitleSettings.DisplayTranslation:
                first = translated ?? original;
                break;
            case SubtitleSettings.DisplayBilingual:
                first = original;
                second = translated;
                break;
            default:
                first = original;
                break;
        }

        _original.SetText(first);
        _translation.SetText(second);
        if (lines.Count > 0)
        {
            HideStatus();
        }
    }

    /// <summary>Shows <paramref name="text"/> where the subtitles are, for <paramref name="duration"/> or until a line is shown.</summary>
    public void ShowStatus(string text, TimeSpan duration)
    {
        if (_lines.Count > 0)
        {
            return;
        }

        _status.SetText(text);
        _statusTimer.Stop();
        _statusTimer.Interval = duration;
        _statusTimer.Start();
    }

    public void HideStatus()
    {
        _statusTimer.Stop();
        _status.SetText(null);
    }

    private void Place()
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var (pictureWidth, pictureHeight) = (width, height);
        if (_videoSize is { Width: > 0, Height: > 0 } video)
        {
            var scale = Math.Min(width / video.Width, height / video.Height);
            (pictureWidth, pictureHeight) = (video.Width * scale, video.Height * scale);
        }

        var fontSize = Math.Clamp(pictureHeight * _fontFactor, MinFontSize, MaxFontSize);
        _original.SetFontSize(fontSize);
        _translation.SetFontSize(fontSize * TranslationScale);
        _status.SetFontSize(Math.Max(MinFontSize, fontSize * 0.6));

        var belowPicture = (height - pictureHeight) / 2;
        var bottom = belowPicture + pictureHeight * _positionFactor;
        if (_controlsVisible)
        {
            bottom = Math.Max(bottom, ControlBarClearance);
        }

        _stack.Margin = new Thickness(0, 0, 0, Math.Min(bottom, Math.Max(0, height - fontSize * 3)));
        _stack.MaxWidth = Math.Max(0, pictureWidth * 0.9);
    }

    /// <summary>One line of text: white, centred, either with a soft dark shadow or on a translucent dark box.</summary>
    private sealed class LineView
    {
        private static readonly SolidColorBrush BoxBrush = new(Windows.UI.Color.FromArgb(0x99, 0, 0, 0));
        private static readonly SolidColorBrush Clear = new(Colors.Transparent);

        private readonly Canvas _shadowHost = new();
        private SpriteVisual? _shadowVisual;

        public LineView()
        {
            Text = new TextBlock
            {
                Foreground = new SolidColorBrush(Colors.White),
                FontWeight = FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            var content = new Grid();
            content.Children.Add(_shadowHost);
            content.Children.Add(Text);
            Root = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                CornerRadius = new CornerRadius(4),
                Child = content,
            };
            Text.SizeChanged += (_, _) => SizeShadow();
        }

        public Border Root { get; }

        public TextBlock Text { get; }

        public void SetText(string? text)
        {
            Text.Text = text ?? string.Empty;
            Root.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        public void SetFontSize(double size)
        {
            Text.FontSize = size;
            Root.Padding = Root.Background == Clear ? new Thickness(0) : new Thickness(size * 0.4, size * 0.12, size * 0.4, size * 0.12);
        }

        public void SetBox(bool box)
        {
            Root.Background = box ? BoxBrush : Clear;
            SetFontSize(Text.FontSize);
            if (box)
            {
                ElementCompositionPreview.SetElementChildVisual(_shadowHost, null);
                _shadowVisual = null;
                return;
            }

            if (_shadowVisual is null)
            {
                var compositor = ElementCompositionPreview.GetElementVisual(_shadowHost).Compositor;
                var shadow = compositor.CreateDropShadow();
                shadow.BlurRadius = 5;
                shadow.Color = Colors.Black;
                shadow.Offset = new Vector3(0, 1, 0);
                shadow.Mask = Text.GetAlphaMask();
                _shadowVisual = compositor.CreateSpriteVisual();
                _shadowVisual.Shadow = shadow;
                ElementCompositionPreview.SetElementChildVisual(_shadowHost, _shadowVisual);
                SizeShadow();
            }
        }

        private void SizeShadow()
        {
            if (_shadowVisual is { } visual)
            {
                visual.Size = new Vector2((float)Text.ActualWidth, (float)Text.ActualHeight);
            }
        }
    }
}
