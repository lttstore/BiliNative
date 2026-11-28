using System.Drawing;
using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace BiliNative.Network.Media;

/// <summary>
/// The filled region of a danmaku mask frame (<see cref="Models.DanmakuMaskFrame.Svg"/>): where danmaku show.
/// Paths are flattened into closed polygons in the coordinates of the frame's view box, which spans the video
/// picture; the fill rule is SVG's default, non-zero.
/// </summary>
public sealed partial class DanmakuMaskShape
{
    private const int CurveSteps = 8;

    private readonly List<Vector2[]> _contours;

    private DanmakuMaskShape(RectangleF viewBox, List<Vector2[]> contours)
    {
        ViewBox = viewBox;
        _contours = contours;
    }

    /// <summary>The frame's view box; the video picture maps onto it.</summary>
    public RectangleF ViewBox { get; }

    /// <summary>Closed polygons, in view box coordinates.</summary>
    public IReadOnlyList<Vector2[]> Contours => _contours;

    /// <summary>Reads the paths of a mask frame, with the transforms of the groups around them.</summary>
    public static DanmakuMaskShape Parse(string svg)
    {
        ArgumentNullException.ThrowIfNull(svg);
        var root = SvgRoot().Match(svg);
        if (!root.Success)
        {
            throw new FormatException("Danmaku mask frame has no svg element.");
        }
        var viewBox = ReadViewBox(root.Groups["attrs"].Value);

        var contours = new List<Vector2[]>();
        var transforms = new Stack<Matrix3x2>();
        transforms.Push(Matrix3x2.Identity);
        foreach (Match element in SvgElement().Matches(svg, root.Index + root.Length))
        {
            var attributes = element.Groups["attrs"].Value;
            if (element.Groups["close"].Success)
            {
                if (transforms.Count > 1)
                {
                    transforms.Pop();
                }
                continue;
            }
            var transform = ReadTransform(Attribute(attributes, "transform")) * transforms.Peek();
            if (element.Groups["name"].Value == "g")
            {
                if (!element.Groups["self"].Success)
                {
                    transforms.Push(transform);
                }
            }
            else if (Attribute(attributes, "d") is { } data)
            {
                AddPath(data, transform, contours);
            }
        }
        return new DanmakuMaskShape(viewBox, contours);
    }

    /// <summary>True when (<paramref name="x"/>, <paramref name="y"/>) in view box coordinates is filled.</summary>
    public bool Contains(float x, float y)
    {
        var winding = 0;
        foreach (var contour in _contours)
        {
            for (var i = 0; i < contour.Length; i++)
            {
                var a = contour[i];
                var b = contour[(i + 1) % contour.Length];
                if ((a.Y <= y) != (b.Y <= y) && a.X + ((y - a.Y) / (b.Y - a.Y) * (b.X - a.X)) > x)
                {
                    winding += b.Y > a.Y ? 1 : -1;
                }
            }
        }
        return winding != 0;
    }

    /// <summary>
    /// Coverage of a <paramref name="width"/> × <paramref name="height"/> image laid over the view box: 255 where the
    /// pixel's centre is filled, 0 elsewhere, rows top to bottom.
    /// </summary>
    public byte[] Rasterize(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var pixels = new byte[width * height];
        var crossings = new List<(float X, int Winding)>();
        var scaleX = width / ViewBox.Width;
        var scaleY = height / ViewBox.Height;
        for (var row = 0; row < height; row++)
        {
            var y = ViewBox.Y + ((row + 0.5f) / scaleY);
            crossings.Clear();
            foreach (var contour in _contours)
            {
                for (var i = 0; i < contour.Length; i++)
                {
                    var a = contour[i];
                    var b = contour[(i + 1) % contour.Length];
                    if ((a.Y <= y) != (b.Y <= y))
                    {
                        var x = a.X + ((y - a.Y) / (b.Y - a.Y) * (b.X - a.X));
                        crossings.Add(((x - ViewBox.X) * scaleX, b.Y > a.Y ? 1 : -1));
                    }
                }
            }
            crossings.Sort(static (p, q) => p.X.CompareTo(q.X));
            var winding = 0;
            for (var i = 0; i < crossings.Count - 1; i++)
            {
                winding += crossings[i].Winding;
                if (winding == 0)
                {
                    continue;
                }
                // Pixels whose centre lies between this crossing and the next.
                var from = Math.Max(0, (int)MathF.Ceiling(crossings[i].X - 0.5f));
                var to = Math.Min(width, (int)MathF.Ceiling(crossings[i + 1].X - 0.5f));
                if (from < to)
                {
                    pixels.AsSpan((row * width) + from, to - from).Fill(255);
                }
            }
        }
        return pixels;
    }

    private static RectangleF ReadViewBox(string attributes)
    {
        if (Attribute(attributes, "viewBox") is { } box)
        {
            var values = Numbers(box);
            if (values.Count == 4 && values[2] > 0 && values[3] > 0)
            {
                return new RectangleF(values[0], values[1], values[2], values[3]);
            }
        }
        var width = Numbers(Attribute(attributes, "width") ?? string.Empty);
        var height = Numbers(Attribute(attributes, "height") ?? string.Empty);
        if (width.Count > 0 && height.Count > 0 && width[0] > 0 && height[0] > 0)
        {
            return new RectangleF(0, 0, width[0], height[0]);
        }
        throw new FormatException("Danmaku mask frame has no size.");
    }

    /// <summary>The matrix of an SVG <c>transform</c> list; functions apply right to left, as in SVG.</summary>
    private static Matrix3x2 ReadTransform(string? text)
    {
        var matrix = Matrix3x2.Identity;
        if (string.IsNullOrWhiteSpace(text))
        {
            return matrix;
        }
        foreach (Match function in TransformFunction().Matches(text))
        {
            var v = Numbers(function.Groups["args"].Value);
            var step = function.Groups["name"].Value switch
            {
                "translate" when v.Count >= 1 => Matrix3x2.CreateTranslation(v[0], v.Count > 1 ? v[1] : 0),
                "scale" when v.Count >= 1 => Matrix3x2.CreateScale(v[0], v.Count > 1 ? v[1] : v[0]),
                "matrix" when v.Count >= 6 => new Matrix3x2(v[0], v[1], v[2], v[3], v[4], v[5]),
                "rotate" when v.Count >= 1 => v.Count >= 3
                    ? Matrix3x2.CreateRotation(v[0] * MathF.PI / 180, new Vector2(v[1], v[2]))
                    : Matrix3x2.CreateRotation(v[0] * MathF.PI / 180),
                _ => Matrix3x2.Identity,
            };
            // System.Numerics multiplies row vectors: the function written first applies last.
            matrix = step * matrix;
        }
        return matrix;
    }

    private static void AddPath(string data, Matrix3x2 transform, List<Vector2[]> contours)
    {
        var reader = new PathReader(data);
        var points = new List<Vector2>();
        Vector2 current = default, start = default, control = default;
        var command = ' ';
        var previous = ' ';

        void Close()
        {
            if (points.Count >= 3)
            {
                contours.Add([.. points.Select(p => Vector2.Transform(p, transform))]);
            }
            points.Clear();
        }

        while (reader.NextCommand(ref command))
        {
            var relative = char.IsLower(command);
            var origin = relative ? current : Vector2.Zero;
            switch (char.ToUpperInvariant(command))
            {
                case 'M':
                    Close();
                    current = origin + reader.Point();
                    start = current;
                    points.Add(current);
                    // Further pairs after a move are lines.
                    command = relative ? 'l' : 'L';
                    break;
                case 'L':
                    current = origin + reader.Point();
                    points.Add(current);
                    break;
                case 'H':
                    current = new Vector2((relative ? current.X : 0) + reader.Number(), current.Y);
                    points.Add(current);
                    break;
                case 'V':
                    current = new Vector2(current.X, (relative ? current.Y : 0) + reader.Number());
                    points.Add(current);
                    break;
                case 'C':
                {
                    var c1 = origin + reader.Point();
                    var c2 = origin + reader.Point();
                    var end = origin + reader.Point();
                    Cubic(points, current, c1, c2, end);
                    (current, control) = (end, c2);
                    break;
                }
                case 'S':
                {
                    var c1 = previous is 'C' or 'S' ? (2 * current) - control : current;
                    var c2 = origin + reader.Point();
                    var end = origin + reader.Point();
                    Cubic(points, current, c1, c2, end);
                    (current, control) = (end, c2);
                    break;
                }
                case 'Q':
                {
                    var c = origin + reader.Point();
                    var end = origin + reader.Point();
                    Quadratic(points, current, c, end);
                    (current, control) = (end, c);
                    break;
                }
                case 'T':
                {
                    var c = previous is 'Q' or 'T' ? (2 * current) - control : current;
                    var end = origin + reader.Point();
                    Quadratic(points, current, c, end);
                    (current, control) = (end, c);
                    break;
                }
                case 'A':
                    // Masks are traced outlines without arcs; an arc is taken as the chord to its end.
                    for (var i = 0; i < 5; i++)
                    {
                        reader.Number();
                    }
                    current = origin + reader.Point();
                    points.Add(current);
                    break;
                case 'Z':
                    Close();
                    current = start;
                    break;
                default:
                    throw new FormatException($"Unsupported path command '{command}'.");
            }
            previous = char.ToUpperInvariant(command);
        }
        Close();
    }

    private static void Cubic(List<Vector2> points, Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3)
    {
        for (var i = 1; i <= CurveSteps; i++)
        {
            var t = (float)i / CurveSteps;
            var u = 1 - t;
            points.Add((u * u * u * p0) + (3 * u * u * t * p1) + (3 * u * t * t * p2) + (t * t * t * p3));
        }
    }

    private static void Quadratic(List<Vector2> points, Vector2 p0, Vector2 p1, Vector2 p2)
    {
        for (var i = 1; i <= CurveSteps; i++)
        {
            var t = (float)i / CurveSteps;
            var u = 1 - t;
            points.Add((u * u * p0) + (2 * u * t * p1) + (t * t * p2));
        }
    }

    private static string? Attribute(string attributes, string name)
    {
        foreach (Match match in SvgAttribute().Matches(attributes))
        {
            if (match.Groups["name"].Value == name)
            {
                return match.Groups["value"].Value;
            }
        }
        return null;
    }

    private static List<float> Numbers(string text)
    {
        var values = new List<float>();
        var reader = new PathReader(text);
        while (reader.HasNumber())
        {
            values.Add(reader.Number());
        }
        return values;
    }

    [GeneratedRegex(@"<svg\b(?<attrs>[^>]*)>", RegexOptions.CultureInvariant)]
    private static partial Regex SvgRoot();

    [GeneratedRegex(@"<(?:(?<close>/)(?:g)\s*>|(?<name>g|path)\b(?<attrs>[^>]*?)(?<self>/)?>)", RegexOptions.CultureInvariant)]
    private static partial Regex SvgElement();

    [GeneratedRegex(@"(?<name>[\w:-]+)\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)')", RegexOptions.CultureInvariant)]
    private static partial Regex SvgAttribute();

    [GeneratedRegex(@"(?<name>translate|scale|matrix|rotate)\s*\((?<args>[^)]*)\)", RegexOptions.CultureInvariant)]
    private static partial Regex TransformFunction();

    /// <summary>Reads SVG path data and number lists: commands, and numbers with or without separators between them.</summary>
    private ref struct PathReader(string text)
    {
        private readonly ReadOnlySpan<char> _text = text;
        private int _position;

        /// <summary>Moves to the next command letter, or keeps <paramref name="command"/> when parameters repeat it.</summary>
        public bool NextCommand(ref char command)
        {
            SkipSeparators();
            if (_position >= _text.Length)
            {
                return false;
            }
            var c = _text[_position];
            if (char.IsAsciiLetter(c) && c is not ('e' or 'E'))
            {
                command = c;
                _position++;
                return true;
            }
            if (command is ' ' or 'z' or 'Z')
            {
                throw new FormatException("Path data has numbers without a command.");
            }
            return true;
        }

        public bool HasNumber()
        {
            SkipSeparators();
            return _position < _text.Length && (char.IsAsciiDigit(_text[_position]) || _text[_position] is '-' or '+' or '.');
        }

        public Vector2 Point() => new(Number(), Number());

        public float Number()
        {
            SkipSeparators();
            var start = _position;
            if (_position < _text.Length && _text[_position] is '-' or '+')
            {
                _position++;
            }
            var dot = false;
            while (_position < _text.Length)
            {
                var c = _text[_position];
                if (char.IsAsciiDigit(c))
                {
                    _position++;
                }
                else if (c == '.' && !dot)
                {
                    dot = true;
                    _position++;
                }
                else if (c is 'e' or 'E' && _position + 1 < _text.Length
                    && (char.IsAsciiDigit(_text[_position + 1]) || _text[_position + 1] is '-' or '+'))
                {
                    _position += 2;
                    while (_position < _text.Length && char.IsAsciiDigit(_text[_position]))
                    {
                        _position++;
                    }
                    break;
                }
                else
                {
                    break;
                }
            }
            if (!float.TryParse(_text[start.._position], NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            {
                throw new FormatException("Invalid number in path data.");
            }
            return value;
        }

        private void SkipSeparators()
        {
            while (_position < _text.Length && (char.IsWhiteSpace(_text[_position]) || _text[_position] == ','))
            {
                _position++;
            }
        }
    }
}
