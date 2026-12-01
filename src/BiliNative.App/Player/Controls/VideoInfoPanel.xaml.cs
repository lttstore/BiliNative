using System.Diagnostics;
using System.Globalization;
using BiliNative.Player;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;

namespace BiliNative.App.Player.Controls;

/// <summary>
/// 视频信息: a layer over the picture that says what is being played and how evenly. The stream that is playing
/// with its size, frame rate, codec and bitrate; what super resolution makes of it; the audio stream; the frame
/// rate of the last ten seconds as a curve that moves with every frame of the display, with its average, its
/// lowest, the mean time between frames and how much the rate varies; the display, dropped frames and the buffer.
/// Nothing is measured or read while it is not shown.
/// </summary>
public sealed partial class VideoInfoPanel : UserControl
{
    /// <summary>The curve leaves this much room above the frame rate of the video.</summary>
    private const double Headroom = 1.25;

    /// <summary>The lowest rate counts as slow below this share of the video's frame rate.</summary>
    private const double SlowShare = 0.8;

    /// <summary>The rate counts as uneven when it varies by more than this many percent of itself.</summary>
    private const double UnevenPercent = 8;

    private static readonly TimeSpan FactsInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan FiguresInterval = TimeSpan.FromMilliseconds(250);

    private readonly DispatcherQueueTimer _factsTimer;
    private MpvPlayer? _player;
    private PlaybackRateMeter? _meter;
    private bool _shown;
    private int _reading;
    private long _figuresAt;
    private double _referenceFps = 30;
    private SizeInt32 _display;
    private bool _superResolutionAsked;

    public VideoInfoPanel()
    {
        InitializeComponent();
        _factsTimer = DispatcherQueue.CreateTimer();
        _factsTimer.Interval = FactsInterval;
        _factsTimer.Tick += (_, _) => ReadFacts();
        Unloaded += (_, _) => IsShown = false;
    }

    /// <summary>Raised when the close button of the layer is pressed.</summary>
    public event Action? CloseRequested;

    /// <summary>The size of the display the picture is on, in pixels.</summary>
    public SizeInt32 DisplaySize
    {
        get => _display;
        set => _display = value;
    }

    /// <summary>Super resolution is chosen for the video, whether or not it enlarges the picture at the moment.</summary>
    public bool IsSuperResolutionAsked
    {
        get => _superResolutionAsked;
        set => _superResolutionAsked = value;
    }

    public bool IsShown
    {
        get => _shown;
        set
        {
            if (_shown == value)
            {
                return;
            }
            _shown = value;
            Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            _meter?.IsRunning = value;
            if (value)
            {
                _figuresAt = 0;
                ReadFacts();
                _factsTimer.Start();
                CompositionTarget.Rendering += OnRendering;
            }
            else
            {
                _factsTimer.Stop();
                CompositionTarget.Rendering -= OnRendering;
            }
        }
    }

    internal void Attach(MpvPlayer player, PlaybackRateMeter meter)
    {
        _player = player;
        _meter = meter;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    private void OnGraphSizeChanged(object sender, SizeChangedEventArgs e) =>
        Graph.Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };

    #region Frame rate

    private void OnRendering(object? sender, object e)
    {
        if (_meter is not { } meter)
        {
            return;
        }
        var rates = meter.Read();
        var now = Stopwatch.GetTimestamp();
        if (meter.ExpectedFps is > 0 and var expected)
        {
            _referenceFps = expected;
        }
        DrawCurve(rates, now);
        if (Stopwatch.GetElapsedTime(_figuresAt, now) >= FiguresInterval || _figuresAt == 0)
        {
            _figuresAt = now;
            ShowFigures(rates);
        }
    }

    private void DrawCurve(RateSample[] rates, long now)
    {
        var width = Graph.ActualWidth;
        var height = Graph.ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }
        var reference = _referenceFps;
        var top = reference * Headroom;
        double Y(double fps) => height - 6 - Math.Min(fps, top) / top * (height - 18);

        // The video's own frame rate, and half of it, to read the curve against.
        Place(FullLine, FullLabel, Y(reference), width, reference);
        Place(HalfLine, HalfLabel, Y(reference / 2), width, reference / 2);

        if (rates.Length < 2)
        {
            Curve.Points = [];
            CurveFill.Points = [];
            CurveEnd.Visibility = Visibility.Collapsed;
            return;
        }
        var history = PlaybackRateMeter.History.TotalSeconds;
        var line = new PointCollection();
        var fill = new PointCollection();
        foreach (var rate in rates)
        {
            var point = new Point(width - Stopwatch.GetElapsedTime(rate.At, now).TotalSeconds / history * width, Y(Math.Max(rate.Fps, 0)));
            line.Add(point);
            fill.Add(point);
        }
        // The latest rate holds up to the right edge, so the curve does not end short of it between readings.
        var last = new Point(width, line[^1].Y);
        line.Add(last);
        fill.Add(last);
        fill.Add(new Point(width, height));
        fill.Add(new Point(line[0].X, height));
        Curve.Points = line;
        CurveFill.Points = fill;
        Canvas.SetLeft(CurveEnd, width - 5.5);
        Canvas.SetTop(CurveEnd, last.Y - 2.5);
        CurveEnd.Visibility = Visibility.Visible;
    }

    private static void Place(Microsoft.UI.Xaml.Shapes.Line line, TextBlock label, double y, double width, double fps)
    {
        y = Math.Round(y) + 0.5;
        line.X1 = 0;
        line.X2 = width;
        line.Y1 = line.Y2 = y;
        label.Text = fps.ToString("0.#", CultureInfo.InvariantCulture);
        Canvas.SetTop(label, y - 14);
    }

    private void ShowFigures(RateSample[] rates)
    {
        if (PlaybackRateMeter.Summarize(rates) is not { } figures)
        {
            NowFps.Text = AverageFps.Text = LowFps.Text = FrameTime.Text = Variation.Text = "—";
            return;
        }
        NowFps.Text = Number(figures.LastFps, "0.0");
        AverageFps.Text = Number(figures.AverageFps, "0.0");
        LowFps.Text = Number(figures.LowFps, "0.0");
        FrameTime.Text = Number(figures.FrameMilliseconds, "0.0");
        Variation.Text = Number(figures.VariationPercent, "0.0");
        var plain = (Brush)Resources["InfoText"];
        var warn = (Brush)Resources["InfoWarn"];
        LowFps.Foreground = figures.LowFps < _referenceFps * SlowShare ? warn : plain;
        Variation.Foreground = figures.VariationPercent > UnevenPercent ? warn : plain;
        if (SuperResolutionRow.Visibility == Visibility.Visible && ScaleTag.Visibility == Visibility.Visible)
        {
            OutputLine.Text = $"{_outputSize} @ {Number(figures.AverageFps, "0.00")} fps";
        }
    }

    #endregion

    #region Streams

    private string _outputSize = string.Empty;

    /// <summary>What the player says about its streams, read off the UI thread: it may answer late while it is busy.</summary>
    private sealed record Facts(
        double Width, double Height, double Fps, string? Codec, double? VideoBitrate, string? Decoder,
        double OutputWidth, double OutputHeight, string? Adapter, bool Vulkan,
        string? AudioCodec, double? SampleRate, double? Channels, double? AudioBitrate,
        double? DisplayFps, double Dropped, double Delayed, double? AvSync, double? Buffered, double? Feed, double Speed);

    private void ReadFacts()
    {
        if (_player is not { } player || Interlocked.Exchange(ref _reading, 1) != 0)
        {
            return;
        }
        _ = Task.Run(() =>
        {
            Facts? facts = null;
            try
            {
                double Value(string name) => player.GetPropertyDouble(name) ?? 0;
                // Frame interpolation renders with Vulkan on the device named by vulkan-device.
                var vulkan = player.GetPropertyString("gpu-api") == "vulkan";
                facts = new Facts(
                    Value("video-params/w"), Value("video-params/h"),
                    player.GetPropertyDouble("container-fps") ?? Value("estimated-vf-fps"),
                    player.GetPropertyString("video-format"), player.GetPropertyDouble("video-bitrate"), player.GetPropertyString("hwdec-current"),
                    Value("video-out-params/w"), Value("video-out-params/h"),
                    player.GetPropertyString(vulkan ? "vulkan-device" : "d3d11-adapter"), vulkan,
                    player.GetPropertyString("audio-codec-name"), player.GetPropertyDouble("audio-params/samplerate"),
                    player.GetPropertyDouble("audio-params/channel-count"), player.GetPropertyDouble("audio-bitrate"),
                    player.GetPropertyDouble("display-fps"), Value("frame-drop-count") + Value("decoder-frame-drop-count"),
                    Value("vo-delayed-frame-count"), player.GetPropertyDouble("avsync"),
                    player.GetPropertyDouble("demuxer-cache-duration"), player.GetPropertyDouble("cache-speed"),
                    player.GetPropertyDouble("speed") ?? 1);
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
            }
            finally
            {
                Volatile.Write(ref _reading, 0);
            }
            if (facts is not null)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_shown)
                    {
                        ShowFacts(facts);
                    }
                });
            }
        });
    }

    private void ShowFacts(Facts f)
    {
        if (f.Width < 1 || f.Height < 1)
        {
            VideoLine.Text = AudioLine.Text = "—";
            VideoDetail.Text = " ";
            SuperResolutionRow.Visibility = Visibility.Collapsed;
        }
        else
        {
            VideoLine.Text = f.Fps > 0 ? $"{Size(f.Width, f.Height)} @ {Number(f.Fps, "0.00")} fps" : Size(f.Width, f.Height);
            VideoDetail.Text = Join(
                VideoCodecName(f.Codec),
                f.VideoBitrate is > 0 and var video ? Number(video / 1_000_000, "0.00") + " Mbps" : null,
                f.Decoder is null or "" or "no" ? "软件解码" : "硬件解码");

            var enlarged = f.OutputWidth > f.Width * 1.01 || f.OutputHeight > f.Height * 1.01;
            SuperResolutionRow.Visibility = enlarged || _superResolutionAsked ? Visibility.Visible : Visibility.Collapsed;
            ScaleTag.Visibility = enlarged ? Visibility.Visible : Visibility.Collapsed;
            if (enlarged)
            {
                var size = Size(f.OutputWidth, f.OutputHeight);
                if (size != _outputSize || OutputLine.Text.Length == 0)
                {
                    _outputSize = size;
                    OutputLine.Text = size;
                }
                ScaleText.Text = "×" + Number(Math.Max(f.OutputWidth / f.Width, f.OutputHeight / f.Height), "0.00");
                OutputDetail.Text = "RTX 视频超分辨率";
            }
            else
            {
                _outputSize = string.Empty;
                OutputLine.Text = "未放大";
                OutputDetail.Text = "画面不大于原始分辨率，或窗口被遮住";
            }
            GraphLabel.Text = enlarged ? "输出帧率（超分后）" : "输出帧率";

            AudioLine.Text = f.AudioCodec is null or ""
                ? "—"
                : Join(
                    AudioCodecName(f.AudioCodec),
                    f.SampleRate is > 0 and var rate ? Number(rate / 1000, "0.#") + " kHz" : null,
                    f.Channels switch { 1 => "单声道", 2 => "立体声", 6 => "5.1 声道", 8 => "7.1 声道", > 0 and var n => $"{n:0} 声道", _ => null },
                    f.AudioBitrate is > 0 and var audio ? Number(audio / 1000, "0") + " kbps" : null);
        }

        DisplayLine.Text = Join(
            _display.Width > 0 ? Join2(Size(_display.Width, _display.Height), f.DisplayFps is > 0 and var hz ? Number(hz, "0.##") + " Hz" : null, " @ ") : null,
            "渲染 " + (f.Adapter is null or "" ? "默认显卡" : f.Adapter) + (f.Vulkan ? "（Vulkan）" : string.Empty));
        DropLine.Text = Join(
            Number(f.Dropped, "0"),
            "延迟帧 " + Number(f.Delayed, "0"),
            f.AvSync is { } sync ? "音画差 " + (sync * 1000).ToString("+0;-0;0", CultureInfo.InvariantCulture) + " ms" : null);
        BufferLine.Text = Join(
            f.Buffered is { } buffered ? Number(buffered, "0.0") + " 秒" : "—",
            f.Feed is > 0 and var feed ? "下载 " + Number(feed / 1024 / 1024, "0.0") + " MB/s" : null);
    }

    private static string VideoCodecName(string? codec) => codec switch
    {
        "h264" => "AVC (H.264)",
        "hevc" => "HEVC (H.265)",
        "av1" => "AV1",
        null or "" => "—",
        _ => codec.ToUpperInvariant(),
    };

    private static string AudioCodecName(string codec) => codec switch
    {
        "aac" => "AAC",
        "flac" => "FLAC",
        "eac3" => "杜比数字+",
        "ac3" => "杜比数字",
        "opus" => "Opus",
        "mp3" => "MP3",
        _ => codec.ToUpperInvariant(),
    };

    private static string Size(double width, double height) => FormattableString.Invariant($"{width:0}×{height:0}");

    private static string Number(double value, string format) => value.ToString(format, CultureInfo.InvariantCulture);

    private static string Join(params string?[] parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrEmpty(p)));

    private static string Join2(string first, string? second, string separator) => second is null ? first : first + separator + second;

    #endregion
}
