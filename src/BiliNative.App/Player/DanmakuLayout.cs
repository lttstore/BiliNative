using System.Globalization;
using System.Text.Json;
using BiliNative.Network.Models;

namespace BiliNative.App.Player;

/// <summary>How danmaku look and where they may go. A danmaku keeps the style that was in effect when it appeared.</summary>
/// <param name="FontScale">Multiplier of the danmaku's own font size (0.5..1.7).</param>
/// <param name="AreaFraction">Share of the height that scrolling and fixed danmaku may occupy (0.1..1).</param>
/// <param name="ScrollSeconds">Time a scrolling danmaku takes to cross the screen.</param>
/// <param name="Opacity">Opacity of the danmaku, 0.1..1.</param>
/// <param name="AvoidSubtitle">Keeps scrolling and fixed danmaku out of the bottom <see cref="DanmakuLayout.SubtitleReserve"/> of the video.</param>
internal sealed record DanmakuStyle(double FontScale, double AreaFraction, double ScrollSeconds, double Opacity, bool AvoidSubtitle);

/// <summary>A style that applies to the danmaku appearing at or after <paramref name="From"/> seconds of playback.</summary>
internal readonly record struct DanmakuStyleChange(double From, DanmakuStyle Style);

/// <summary>Layout and filter settings of one danmaku layout.</summary>
/// <param name="StageWidth">Layout width; matches the aspect ratio of the displayed video rectangle.</param>
/// <param name="StageHeight">Layout height; layout units correspond to CSS pixels of the official player.</param>
/// <param name="Styles">
/// Styles by playback time, ordered by <see cref="DanmakuStyleChange.From"/>; the first applies from the start
/// whatever its time. Danmaku of a later style make room for those of earlier ones that are still on screen.
/// </param>
internal sealed record DanmakuLayoutOptions(
    int StageWidth,
    int StageHeight,
    IReadOnlyList<DanmakuStyleChange> Styles,
    bool BlockScroll,
    bool BlockTopBottom,
    bool BlockColor,
    bool BlockAdvanced)
{
    /// <summary>Display time of top and bottom danmaku.</summary>
    public const double FixedSeconds = 4;
}

internal enum DanmakuKind : byte
{
    /// <summary>Moves horizontally at constant speed for its whole life.</summary>
    Scroll,

    /// <summary>Top or bottom danmaku, centred on <see cref="DanmakuPlacement.X"/>.</summary>
    Fixed,

    /// <summary>Positioned (mode 7) danmaku with optional motion, fade and rotation.</summary>
    Advanced,
}

/// <summary>
/// One danmaku as it is shown: what to draw and where it is at every moment of its life. Positions are in layout
/// units and refer to the top-left corner of the text cell of the first line (the horizontal centre for
/// <see cref="DanmakuKind.Fixed"/>).
/// </summary>
internal sealed record DanmakuPlacement
{
    public required DanmakuKind Kind { get; init; }

    public required string Text { get; init; }

    /// <summary>RGB888.</summary>
    public required int Color { get; init; }

    /// <summary>Em size in layout units.</summary>
    public required double FontSize { get; init; }

    /// <summary>Draws the frame that marks the account's own danmaku.</summary>
    public bool Framed { get; init; }

    /// <summary>Opacity of the whole danmaku, on top of any fade of its own.</summary>
    public double Opacity { get; init; } = 1;

    /// <summary>Playback time at which the danmaku appears, in seconds.</summary>
    public required double Start { get; init; }

    public required double Duration { get; init; }

    public required double X { get; init; }

    public required double Y { get; init; }

    /// <summary>Position at the end of the motion.</summary>
    public double ToX { get; init; }

    public double ToY { get; init; }

    /// <summary>Advanced danmaku: the motion starts this long after <see cref="Start"/> and takes <see cref="MoveDuration"/>.</summary>
    public double MoveDelay { get; init; }

    public double MoveDuration { get; init; }

    public double AlphaFrom { get; init; } = 1;

    public double AlphaTo { get; init; } = 1;

    /// <summary>Clockwise rotation in degrees around the anchor.</summary>
    public double RotateZ { get; init; }

    public double RotateY { get; init; }

    public double End => Start + Duration;
}

/// <summary>The danmaku of one part laid out for one stage size, ordered by start time and indexed by time bucket.</summary>
internal sealed class DanmakuLayoutResult
{
    /// <summary>Length of the time buckets danmaku are drawn and released in.</summary>
    public const double BucketSeconds = 2;

    private readonly DanmakuPlacement[] _items;
    private readonly int[] _bucketOffsets;
    private readonly double[] _bucketEnds;

    public DanmakuLayoutResult(DanmakuLayoutOptions options, DanmakuPlacement[] items)
    {
        Options = options;
        _items = items;
        var buckets = items.Length == 0 ? 0 : BucketOf(items[^1].Start) + 1;
        _bucketOffsets = new int[buckets + 1];
        _bucketEnds = new double[buckets];
        var next = 0;
        for (var i = 0; i < items.Length; i++)
        {
            var bucket = BucketOf(items[i].Start);
            while (next <= bucket)
            {
                _bucketOffsets[next++] = i;
            }
            _bucketEnds[bucket] = Math.Max(_bucketEnds[bucket], items[i].End);
            MaxDuration = Math.Max(MaxDuration, items[i].Duration);
        }
        while (next <= buckets)
        {
            _bucketOffsets[next++] = items.Length;
        }
    }

    public DanmakuLayoutOptions Options { get; }

    public int Count => _items.Length;

    public int BucketCount => _bucketEnds.Length;

    /// <summary>Longest life of a danmaku in the layout, in seconds.</summary>
    public double MaxDuration { get; }

    public static int BucketOf(double seconds) => Math.Max(0, (int)Math.Floor(seconds / BucketSeconds));

    /// <summary>Danmaku that start within the bucket.</summary>
    public ReadOnlySpan<DanmakuPlacement> Bucket(int index) =>
        index >= 0 && index < _bucketEnds.Length
            ? _items.AsSpan(_bucketOffsets[index], _bucketOffsets[index + 1] - _bucketOffsets[index])
            : default;

    /// <summary>Time at which the last danmaku of the bucket has gone.</summary>
    public double BucketEnd(int index) => index >= 0 && index < _bucketEnds.Length ? _bucketEnds[index] : 0;
}

/// <summary>
/// Lays out danmaku the way the official web player does: bold text with line height 1.125, lanes without overlap,
/// and danmaku that would overlap in every lane dropped.
/// </summary>
internal static class DanmakuLayout
{
    /// <summary>
    /// Height of the text cell (ascent plus descent) of Microsoft YaHei Bold in em. Text is placed by its cell,
    /// which is taller than the 1.125 line box and centred on it.
    /// </summary>
    public const double CellPerEm = 2703.0 / 2048.0;

    /// <summary>Distance from the top of the text cell to the baseline, in em.</summary>
    public const double AscentPerEm = 2167.0 / 2048.0;

    public const double LineHeight = 1.125;

    /// <summary>Space between the text of the account's own danmaku and the frame around it.</summary>
    public const double OwnFramePadding = 2;

    /// <summary>
    /// Share of the video height at the bottom that 防挡字幕 keeps free: scrolling and top danmaku stay above it
    /// and bottom danmaku stack upwards from its top edge, as in the official web player.
    /// </summary>
    public const double SubtitleReserve = 0.15;

    /// <summary>Extra width credited to a scrolling danmaku so an underestimated text width never pops out early.</summary>
    private const double WidthSafety = 1.06;

    /// <summary>Horizontal gap kept between consecutive danmaku of one lane, in em.</summary>
    private const double LaneGapEm = 0.5;

    /// <summary>Reference stage of advanced (mode 7) danmaku whose coordinates are given in pixels.</summary>
    private const double AdvancedStageWidth = 682;
    private const double AdvancedStageHeight = 438;

    /// <summary>Advance widths of U+0020..U+007E in Microsoft YaHei Bold, in hundredths of an em.</summary>
    private static ReadOnlySpan<byte> AsciiWidths =>
    [
        30, 35, 52, 64, 62, 93, 91, 31, 39, 39, 49, 76, 29, 44, 29, 47, 62, 62, 62, 62, 62, 62, 62, 62, 62, 62, 29, 29,
        76, 76, 76, 47, 103, 75, 68, 67, 79, 57, 56, 77, 82, 34, 47, 69, 55, 103, 85, 82, 66, 82, 70, 60, 63, 78, 71,
        108, 70, 65, 65, 39, 46, 39, 76, 45, 33, 58, 67, 52, 66, 58, 41, 66, 65, 30, 30, 60, 30, 98, 65, 66, 67, 66,
        42, 49, 41, 65, 58, 85, 58, 57, 51, 39, 34, 39, 76,
    ];

    /// <summary>
    /// Lays out <paramref name="items"/>, which must be sorted by progress. The account's own danmaku are framed
    /// and always shown: no filter hides them and a full screen does not drop them.
    /// </summary>
    /// <param name="stackOverlapping">Keeps danmaku that fit no lane, on top of others (load tests).</param>
    public static DanmakuLayoutResult Build(IReadOnlyList<DanmakuItem> items, DanmakuLayoutOptions options, bool stackOverlapping = false)
    {
        var styles = options.Styles;
        var state = new LayoutState(options, styles[0].Style, stackOverlapping);
        var nextStyle = 1;
        var placed = new List<DanmakuPlacement>(items.Count);
        foreach (var item in items)
        {
            var start = item.ProgressMilliseconds / 1000.0;
            while (nextStyle < styles.Count && start >= styles[nextStyle].From)
            {
                state.SetStyle(styles[nextStyle].Style, styles[nextStyle].From);
                nextStyle++;
            }
            DanmakuPlacement? placement = null;
            switch (item.Mode)
            {
                case DanmakuMode.Scroll:
                case DanmakuMode.Reverse:
                    if (item.IsOwn || (!options.BlockScroll && Accepts(item, options)))
                    {
                        placement = state.PlaceScrolling(item);
                    }
                    break;
                case DanmakuMode.Top:
                case DanmakuMode.Bottom:
                    if (item.IsOwn || (!options.BlockTopBottom && Accepts(item, options)))
                    {
                        placement = state.PlaceFixed(item);
                    }
                    break;
                case DanmakuMode.Advanced:
                    if (!options.BlockAdvanced && Accepts(item, options))
                    {
                        placement = state.PlaceAdvanced(item);
                    }
                    break;
            }
            if (placement is not null)
            {
                placed.Add(placement);
            }
        }
        return new DanmakuLayoutResult(options, [.. placed]);
    }

    private static bool Accepts(DanmakuItem item, DanmakuLayoutOptions options) =>
        item.Content.Length > 0 && !(options.BlockColor && item.Color != 0xFFFFFF);

    /// <summary>Estimated advance width of the widest line, in em.</summary>
    private static double MeasureEm(string text, out int lines)
    {
        lines = 1;
        double widest = 0, current = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\n')
            {
                lines++;
                widest = Math.Max(widest, current);
                current = 0;
            }
            else if (c is >= ' ' and <= '~')
            {
                current += AsciiWidths[c - ' '] / 100.0;
            }
            else if (char.IsLowSurrogate(c) || c == '\r' || (c >= '​' && c <= '‏'))
            {
                // Second half of a surrogate pair, carriage return or zero-width character.
            }
            else
            {
                current += c < 'Ͱ' ? 0.6 : 1.0;
            }
        }
        return Math.Max(widest, current);
    }

    private sealed class LayoutState
    {
        /// <summary>Overlap below which two vertical ranges are taken as merely touching.</summary>
        private const double Touching = 0.01;

        private readonly DanmakuLayoutOptions _o;
        private readonly bool _stackOverlapping;

        /// <summary>Danmaku of earlier styles that may still be on screen, by the room they take.</summary>
        private readonly List<Blocker> _carried = [];
        private int _stacked;

        private DanmakuStyle _style = null!;
        private double _laneHeight;

        /// <summary>Bottom edge that bottom danmaku stack upwards from.</summary>
        private double _baseline;
        private ScrollLane[] _scroll = [];
        private ScrollLane[] _reverse = [];
        private double[] _top = [];
        private double[] _bottom = [];

        public LayoutState(DanmakuLayoutOptions options, DanmakuStyle style, bool stackOverlapping)
        {
            _o = options;
            _stackOverlapping = stackOverlapping;
            SetStyle(style, double.NegativeInfinity);
        }

        /// <summary>
        /// Lays out the danmaku that appear from <paramref name="at"/> on in <paramref name="style"/>. What the
        /// lanes of the previous style still hold then is kept as room the new lanes must leave free.
        /// </summary>
        public void SetStyle(DanmakuStyle style, double at)
        {
            Prune(at);
            for (var i = 0; i < _scroll.Length; i++)
            {
                var top = i * _laneHeight;
                if (_scroll[i].Start + _scroll[i].Duration > at)
                {
                    _carried.Add(new Blocker(BlockerKind.Scroll, top, top + _laneHeight, _scroll[i].Start + _scroll[i].Duration, _scroll[i]));
                }
                if (_reverse[i].Start + _reverse[i].Duration > at)
                {
                    _carried.Add(new Blocker(BlockerKind.Reverse, top, top + _laneHeight, _reverse[i].Start + _reverse[i].Duration, _reverse[i]));
                }
                if (_top[i] > at)
                {
                    _carried.Add(new Blocker(BlockerKind.Top, top, top + _laneHeight, _top[i], default));
                }
                if (_bottom[i] > at)
                {
                    var bottom = _baseline - (i * _laneHeight);
                    _carried.Add(new Blocker(BlockerKind.Bottom, bottom - _laneHeight, bottom, _bottom[i], default));
                }
            }

            _style = style;
            _laneHeight = 25 * style.FontScale * LineHeight;
            var reach = Math.Clamp(style.AreaFraction, 0.05, 1);
            if (style.AvoidSubtitle)
            {
                reach = Math.Min(reach, 1 - SubtitleReserve);
            }
            _baseline = style.AvoidSubtitle ? _o.StageHeight * (1 - SubtitleReserve) : _o.StageHeight;
            var lanes = Math.Max(1, (int)Math.Floor(_o.StageHeight * reach / _laneHeight));
            _scroll = new ScrollLane[lanes];
            _reverse = new ScrollLane[lanes];
            _top = new double[lanes];
            _bottom = new double[lanes];
            Array.Fill(_top, double.NegativeInfinity);
            Array.Fill(_bottom, double.NegativeInfinity);
            for (var i = 0; i < lanes; i++)
            {
                _scroll[i].Start = _reverse[i].Start = double.NegativeInfinity;
            }
        }

        /// <summary>Forgets the carried danmaku that have gone by <paramref name="time"/>.</summary>
        private void Prune(double time)
        {
            for (var i = _carried.Count - 1; i >= 0; i--)
            {
                if (_carried[i].End <= time)
                {
                    _carried.RemoveAt(i);
                }
            }
        }

        /// <summary>True when no carried danmaku of <paramref name="kind"/> in the range keeps a new one out.</summary>
        private bool CarriedAdmits(BlockerKind kind, double top, double bottom, double start, double speed, double duration, double gap)
        {
            foreach (var blocker in _carried)
            {                if (blocker.Kind != kind || blocker.Top >= bottom - Touching || top >= blocker.Bottom - Touching)
                {
                    continue;
                }
                var admits = kind is BlockerKind.Scroll or BlockerKind.Reverse
                    ? blocker.Lane.Admits(start, speed, _o.StageWidth, duration, gap)
                    : blocker.End <= start;
                if (!admits)
                {
                    return false;
                }
            }
            return true;
        }

        private int LanesFor(double fontPx, int lines) =>
            Math.Max(1, (int)Math.Ceiling(fontPx * LineHeight * lines / _laneHeight - 0.01));

        /// <summary>Top edge of the text cell for a line box starting at <paramref name="laneTop"/>.</summary>
        private static double CellTop(double laneTop, double fontPx) => laneTop + fontPx * (LineHeight - CellPerEm) / 2;

        public DanmakuPlacement? PlaceScrolling(DanmakuItem item)
        {
            var fontPx = item.FontSize * _style.FontScale;
            var textWidth = MeasureEm(item.Content, out var lines) * fontPx;
            var width = (textWidth * WidthSafety) + 2;
            var start = item.ProgressMilliseconds / 1000.0;
            var duration = _style.ScrollSeconds;
            var screen = (double)_o.StageWidth;
            var speed = (screen + width) / duration;
            var gap = LaneGapEm * fontPx;
            var reverse = item.Mode == DanmakuMode.Reverse;
            var lanes = reverse ? _reverse : _scroll;
            var kind = reverse ? BlockerKind.Reverse : BlockerKind.Scroll;
            var span = LanesFor(fontPx, lines);
            if (_carried.Count > 0)
            {
                Prune(start);
            }

            var lane = -1;
            for (var i = 0; i + span <= lanes.Length && lane < 0; i++)
            {
                var fits = true;
                for (var k = i; k < i + span && fits; k++)
                {
                    fits = lanes[k].Admits(start, speed, screen, duration, gap);
                }
                if (fits && (_carried.Count == 0
                    || CarriedAdmits(kind, i * _laneHeight, (i + span) * _laneHeight, start, speed, duration, gap)))
                {
                    lane = i;
                }
            }
            if (lane < 0)
            {
                if (_stackOverlapping)
                {
                    lane = _stacked++ % Math.Max(1, lanes.Length - span + 1);
                }
                else if (!item.IsOwn)
                {
                    // Every lane would overlap: the official player drops the danmaku rather than stacking it.
                    return null;
                }
                else
                {
                    lane = 0;
                }
            }
            for (var k = lane; k < Math.Min(lane + span, lanes.Length); k++)
            {
                lanes[k] = new ScrollLane { Start = start, Width = width, Speed = speed, Duration = duration };
            }

            var y = CellTop(lane * _laneHeight, fontPx);
            var (fromX, toX) = item.Mode == DanmakuMode.Reverse ? (-width, screen) : (screen, -width);
            return new DanmakuPlacement
            {
                Kind = DanmakuKind.Scroll,
                Text = item.Content,
                Color = item.Color & 0xFFFFFF,
                FontSize = fontPx,
                Framed = item.IsOwn,
                Opacity = _style.Opacity,
                Start = start,
                Duration = duration,
                X = fromX,
                Y = y,
                ToX = toX,
                ToY = y,
            };
        }

        public DanmakuPlacement? PlaceFixed(DanmakuItem item)
        {
            var fontPx = item.FontSize * _style.FontScale;
            MeasureEm(item.Content, out var lines);
            var start = item.ProgressMilliseconds / 1000.0;
            var end = start + DanmakuLayoutOptions.FixedSeconds;
            var isTop = item.Mode == DanmakuMode.Top;
            var busy = isTop ? _top : _bottom;
            var span = LanesFor(fontPx, lines);
            if (_carried.Count > 0)
            {
                Prune(start);
            }

            var lane = -1;
            for (var i = 0; i + span <= busy.Length && lane < 0; i++)
            {
                var fits = true;
                for (var k = i; k < i + span && fits; k++)
                {
                    fits = busy[k] <= start;
                }
                if (fits && _carried.Count > 0)
                {
                    fits = isTop
                        ? CarriedAdmits(BlockerKind.Top, i * _laneHeight, (i + span) * _laneHeight, start, 0, 0, 0)
                        : CarriedAdmits(BlockerKind.Bottom, _baseline - ((i + span) * _laneHeight), _baseline - (i * _laneHeight), start, 0, 0, 0);
                }
                if (fits)
                {
                    lane = i;
                }
            }
            if (lane < 0)
            {
                if (!item.IsOwn)
                {
                    return null;
                }
                lane = 0;
                span = Math.Min(span, busy.Length);
            }
            for (var k = lane; k < lane + span; k++)
            {
                busy[k] = end;
            }

            // Top lanes stack downwards from the top edge, bottom lanes upwards from the bottom edge.
            var laneTop = isTop ? lane * _laneHeight : _baseline - ((lane + span) * _laneHeight);
            var y = CellTop(laneTop, fontPx);
            var x = _o.StageWidth / 2.0;
            return new DanmakuPlacement
            {
                Kind = DanmakuKind.Fixed,
                Text = item.Content,
                Color = item.Color & 0xFFFFFF,
                FontSize = fontPx,
                Framed = item.IsOwn,
                Opacity = _style.Opacity,
                Start = start,
                Duration = DanmakuLayoutOptions.FixedSeconds,
                X = x,
                Y = y,
                ToX = x,
                ToY = y,
            };
        }

        /// <summary>
        /// Mode 7 content is a JSON array: [x, y, "alphaFrom-alphaTo", durationSeconds, text, rotateZ, rotateY,
        /// toX, toY, moveDurationMs, moveDelayMs, stroke, font, linear]. Coordinates written with a decimal point
        /// and at most 1 are fractions of the stage, others are pixels of the 682x438 reference stage.
        /// </summary>
        public DanmakuPlacement? PlaceAdvanced(DanmakuItem item)
        {
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(item.Content);
            }
            catch (JsonException)
            {
                return null;
            }
            using (document)
            {
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() < 5)
                {
                    return null;
                }
                var text = Str(root[4]).Replace("/n", "\n", StringComparison.Ordinal);
                if (text.Length == 0)
                {
                    return null;
                }
                var x = Coord(root[0], _o.StageWidth, AdvancedStageWidth);
                var y = Coord(root[1], _o.StageHeight, AdvancedStageHeight);
                var (alphaFrom, alphaTo) = ParseAlpha(Str(root[2]));
                var duration = Math.Clamp(Num(root[3], 4), 0.1, 60);
                var move = root.GetArrayLength() > 8;
                var toX = move ? Coord(root[7], _o.StageWidth, AdvancedStageWidth) : x;
                var toY = move ? Coord(root[8], _o.StageHeight, AdvancedStageHeight) : y;
                if (Math.Abs(toX - x) <= 0.05 && Math.Abs(toY - y) <= 0.05)
                {
                    (toX, toY) = (x, y);
                }
                return new DanmakuPlacement
                {
                    Kind = DanmakuKind.Advanced,
                    Text = text,
                    Color = item.Color & 0xFFFFFF,
                    FontSize = item.FontSize * _style.FontScale,
                    Opacity = _style.Opacity,
                    Start = item.ProgressMilliseconds / 1000.0,
                    Duration = duration,
                    X = x,
                    Y = y,
                    ToX = toX,
                    ToY = toY,
                    MoveDelay = Math.Max(0, Arg(root, 10)) / 1000,
                    MoveDuration = Math.Max(0.001, Arg(root, 9, duration * 1000) / 1000),
                    AlphaFrom = alphaFrom,
                    AlphaTo = alphaTo,
                    RotateZ = Arg(root, 5),
                    RotateY = Arg(root, 6),
                };
            }
        }

        private static string Str(JsonElement e) => e.ValueKind switch
        {
            JsonValueKind.String => e.GetString() ?? string.Empty,
            JsonValueKind.Number => e.GetRawText(),
            _ => string.Empty,
        };

        private static double Num(JsonElement e, double fallback) =>
            double.TryParse(Str(e), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
                ? value
                : fallback;

        private static double Arg(JsonElement array, int index, double fallback = 0) =>
            array.GetArrayLength() > index ? Num(array[index], fallback) : fallback;

        private static double Coord(JsonElement e, double stage, double reference)
        {
            var raw = Str(e);
            var value = Num(e, 0);
            var fractional = raw.Contains('.', StringComparison.Ordinal) && value is >= 0 and <= 1;
            return fractional ? value * stage : value * stage / reference;
        }

        private static (double From, double To) ParseAlpha(string raw)
        {
            var dash = raw.IndexOf('-', 1 < raw.Length ? 1 : 0);
            double Parse(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, 0, 1) : 1;
            return dash > 0 ? (Parse(raw[..dash]), Parse(raw[(dash + 1)..])) : (Parse(raw), Parse(raw));
        }
    }

    private enum BlockerKind : byte
    {
        Scroll,
        Reverse,
        Top,
        Bottom,
    }

    /// <summary>
    /// The room a danmaku of an earlier style takes: rows <paramref name="Top"/>..<paramref name="Bottom"/> of
    /// the stage until <paramref name="End"/>; for scrolling danmaku, <paramref name="Lane"/> says when a later
    /// one may follow it.
    /// </summary>
    private readonly record struct Blocker(BlockerKind Kind, double Top, double Bottom, double End, ScrollLane Lane);

    /// <summary>The last scrolling danmaku placed in a lane.</summary>
    private struct ScrollLane
    {
        public double Start;
        public double Width;
        public double Speed;
        public double Duration;

        /// <summary>
        /// A new danmaku may enter when the previous one has fully entered plus a gap, and will not catch up with
        /// it before the previous one leaves the screen.
        /// </summary>
        public readonly bool Admits(double start, double speed, double screen, double duration, double gap)
        {
            var elapsed = start - Start;
            if (elapsed >= Duration)
            {
                return true;
            }
            if (elapsed * Speed < Width + gap)
            {
                return false;
            }
            return start + (screen / speed) >= Start + Duration;
        }
    }
}
