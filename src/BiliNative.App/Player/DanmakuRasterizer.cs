using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace BiliNative.App.Player;

/// <summary>An image that holds the drawn text of several danmaku, as a PNG file.</summary>
internal sealed record DanmakuRasterPage(byte[] Png, int Width, int Height);

/// <summary>Where one danmaku lies in its page.</summary>
/// <param name="Page">Index of the page, or -1 when the danmaku has nothing to draw.</param>
/// <param name="AnchorX">Left edge of the text cell, in pixels from the left of the region.</param>
/// <param name="AnchorY">Top edge of the text cell of the first line, in pixels from the top of the region.</param>
/// <param name="CenterX">Horizontal centre of the text, in pixels from the left of the region.</param>
/// <param name="Scale">Pixels per layout unit the danmaku was drawn at.</param>
internal readonly record struct DanmakuRasterSprite(
    int Page, int X, int Y, int Width, int Height, float AnchorX, float AnchorY, float CenterX, float Scale);

/// <summary>The drawn danmaku of one time bucket: <see cref="Sprites"/> is parallel to the danmaku given.</summary>
internal sealed record DanmakuRaster(DanmakuRasterPage[] Pages, DanmakuRasterSprite[] Sprites);

/// <summary>
/// Draws danmaku text as the official player shows it: Microsoft YaHei Bold filled in the danmaku's colour over a
/// one-unit outline with round joins, black except around black text. Each danmaku is drawn once, at the pixel
/// size it is shown at, and packed with the others of its time bucket into a few images; equal danmaku share
/// one drawing. An instance belongs to one thread.
/// </summary>
internal sealed unsafe partial class DanmakuRasterizer : IDisposable
{
    private const string FontName = "Microsoft YaHei";
    private const int FontStyleBold = 1;

    /// <summary>Outline width in layout units.</summary>
    private const double Outline = 1;

    private const int PageWidth = 2048;
    private const int MaxPageHeight = 2048;

    /// <summary>Widest region drawn at full scale; longer text is drawn smaller and stretched.</summary>
    private const int MaxRegionWidth = 8000;

    private static readonly Lock StartupSync = new();
    private static bool s_started;

    private readonly nint _family;
    private readonly nint _format;
    private readonly nint _brush;
    private readonly nint _pen;

    /// <summary>Distance from the top of the layout rectangle to the baseline, in em, as GDI+ places text.</summary>
    private readonly double _ascentPerEm;

    public DanmakuRasterizer()
    {
        EnsureStarted();
        if (GdipCreateFontFamilyFromName(FontName, 0, out _family) != 0 || _family == 0)
        {
            Check(GdipGetGenericFontFamilySansSerif(out _family));
        }
        Check(GdipGetEmHeight(_family, FontStyleBold, out var emHeight));
        Check(GdipGetCellAscent(_family, FontStyleBold, out var cellAscent));
        _ascentPerEm = emHeight > 0 ? (double)cellAscent / emHeight : DanmakuLayout.AscentPerEm;

        Check(GdipStringFormatGetGenericTypographic(out var typographic));
        Check(GdipCloneStringFormat(typographic, out _format));
        Check(GdipGetStringFormatFlags(_format, out var flags));
        // NoWrap | MeasureTrailingSpaces | NoClip.
        Check(GdipSetStringFormatFlags(_format, flags | 0x1000 | 0x0800 | 0x4000));
        Check(GdipCreateSolidFill(0xFF000000, out _brush));
        Check(GdipCreatePen1(0xFF000000, 1, 2 /* UnitPixel */, out _pen));
        Check(GdipSetPenLineJoin(_pen, 2 /* LineJoinRound */));
    }

    public void Dispose()
    {
        GdipDeletePen(_pen);
        GdipDeleteBrush(_brush);
        GdipDeleteStringFormat(_format);
        // The font family is shared and owned by GDI+.
    }

    /// <summary>Draws <paramref name="items"/> at <paramref name="scale"/> pixels per layout unit.</summary>
    public DanmakuRaster Render(ReadOnlySpan<DanmakuPlacement> items, double scale, CancellationToken cancellation = default)
    {
        var sprites = new DanmakuRasterSprite[items.Length];
        var glyphs = new List<Glyph>(items.Length);
        var byKey = new Dictionary<GlyphKey, int>(items.Length);
        var glyphOf = new int[items.Length];
        try
        {
            for (var i = 0; i < items.Length; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                var item = items[i];
                var key = new GlyphKey(item.Text, item.Color, item.FontSize, item.Framed);
                if (!byKey.TryGetValue(key, out var index))
                {
                    index = -1;
                    if (Measure(item, scale) is { } glyph)
                    {
                        index = glyphs.Count;
                        glyphs.Add(glyph);
                    }
                    byKey.Add(key, index);
                }
                glyphOf[i] = index;
            }

            var pages = Pack(glyphs);
            var rendered = new DanmakuRasterPage[pages.Count];
            for (var p = 0; p < pages.Count; p++)
            {
                cancellation.ThrowIfCancellationRequested();
                rendered[p] = Draw(pages[p], glyphs);
            }

            for (var i = 0; i < items.Length; i++)
            {
                if (glyphOf[i] < 0)
                {
                    sprites[i] = new DanmakuRasterSprite(-1, 0, 0, 0, 0, 0, 0, 0, (float)scale);
                    continue;
                }
                var g = glyphs[glyphOf[i]];
                sprites[i] = new DanmakuRasterSprite(
                    g.Page, g.X, g.Y, g.Width, g.Height, g.OriginX, g.OriginY, g.OriginX + g.InkCenter, (float)g.Scale);
            }
            return new DanmakuRaster(rendered, sprites);
        }
        finally
        {
            foreach (var glyph in glyphs)
            {
                GdipDeletePath(glyph.Path);
            }
        }
    }

    /// <summary>Builds the outline of the text and sizes the region it needs; null when there is nothing to draw.</summary>
    private Glyph? Measure(DanmakuPlacement item, double scale)
    {
        for (var attempt = 0; ; attempt++)
        {
            var em = item.FontSize * scale;
            var border = Math.Max(1, Outline * scale);
            Check(GdipCreatePath(1 /* FillModeWinding */, out var path));
            var lines = 0;
            // The baseline lies at the font's ascent below the top of the text cell, whichever ascent GDI+ measures from.
            var top = (DanmakuLayout.AscentPerEm - _ascentPerEm) * em;
            foreach (var range in item.Text.AsSpan().Split('\n'))
            {
                var line = item.Text.AsSpan(range).TrimEnd('\r');
                if (line.Length > 0)
                {
                    var layout = new RectF { X = 0, Y = (float)(top + (lines * DanmakuLayout.CellPerEm * em)) };
                    fixed (char* text = line)
                    {
                        GdipAddPathString(path, text, line.Length, _family, FontStyleBold, (float)em, &layout, _format);
                    }
                }
                lines++;
            }

            RectF ink;
            if (GdipGetPathWorldBounds(path, &ink, 0, 0) != 0 || ink.Width <= 0 || ink.Height <= 0)
            {
                GdipDeletePath(path);
                return null;
            }

            double left = Math.Min(0, ink.X) - border;
            double topEdge = Math.Min(0, ink.Y) - border;
            double right = ink.X + ink.Width + border;
            double bottom = ink.Y + ink.Height + border;
            var frame = default(FrameRect);
            if (item.Framed)
            {
                // The frame spans the line box of the danmaku, which the text cell overhangs at top and bottom.
                var padding = DanmakuLayout.OwnFramePadding * scale;
                var thickness = Math.Max(1, Math.Round(scale));
                var frameLeft = Math.Floor(-padding);
                var frameTop = Math.Round(item.FontSize * scale * (DanmakuLayout.CellPerEm - DanmakuLayout.LineHeight) / 2);
                var frameRight = Math.Ceiling(ink.X + ink.Width + padding);
                var frameBottom = frameTop + Math.Round(item.FontSize * scale * DanmakuLayout.LineHeight * lines);
                frame = new FrameRect((float)frameLeft, (float)frameTop, (float)frameRight, (float)frameBottom, (float)thickness);
                left = Math.Min(left, frameLeft);
                topEdge = Math.Min(topEdge, frameTop);
                right = Math.Max(right, frameRight);
                bottom = Math.Max(bottom, frameBottom);
            }

            var x0 = (int)Math.Floor(left) - 1;
            var y0 = (int)Math.Floor(topEdge) - 1;
            var width = (int)Math.Ceiling(right) + 1 - x0;
            var height = (int)Math.Ceiling(bottom) + 1 - y0;
            if ((width > MaxRegionWidth || height > MaxPageHeight) && attempt == 0)
            {
                GdipDeletePath(path);
                scale *= Math.Min((double)MaxRegionWidth / width, (double)MaxPageHeight / height) * 0.98;
                continue;
            }
            return new Glyph
            {
                Path = path,
                Width = Math.Min(width, MaxRegionWidth),
                Height = Math.Min(height, MaxPageHeight),
                OriginX = -x0,
                OriginY = -y0,
                InkCenter = ink.X + (ink.Width / 2),
                Border = (float)border,
                Scale = scale,
                Color = item.Color,
                Frame = frame,
            };
        }
    }

    /// <summary>Places the regions on shelves, tallest first; a region wider than a page gets a page of its own.</summary>
    private static List<PageLayout> Pack(List<Glyph> glyphs)
    {
        var order = new int[glyphs.Count];
        for (var i = 0; i < order.Length; i++)
        {
            order[i] = i;
        }
        Array.Sort(order, (a, b) => glyphs[b].Height != glyphs[a].Height ? glyphs[b].Height.CompareTo(glyphs[a].Height) : a.CompareTo(b));

        var pages = new List<PageLayout>();
        PageLayout? page = null;
        int shelfX = 0, shelfY = 0, shelfHeight = 0;
        foreach (var index in order)
        {
            var glyph = glyphs[index];
            if (glyph.Width > PageWidth)
            {
                glyph.Page = pages.Count;
                glyph.X = glyph.Y = 0;
                pages.Add(new PageLayout { Width = glyph.Width, Height = glyph.Height, Glyphs = { index } });
                continue;
            }
            if (page is null || shelfX + glyph.Width > PageWidth)
            {
                shelfY += shelfHeight;
                shelfX = 0;
                shelfHeight = 0;
            }
            if (page is null || shelfY + glyph.Height > MaxPageHeight)
            {
                page = new PageLayout { Width = PageWidth, Index = pages.Count };
                pages.Add(page);
                shelfX = shelfY = shelfHeight = 0;
            }
            glyph.Page = page.Index;
            glyph.X = shelfX;
            glyph.Y = shelfY;
            page.Glyphs.Add(index);
            shelfX += glyph.Width;
            shelfHeight = Math.Max(shelfHeight, glyph.Height);
            page.Height = Math.Max(page.Height, shelfY + glyph.Height);
            page.UsedWidth = Math.Max(page.UsedWidth, shelfX);
        }
        for (var i = 0; i < pages.Count; i++)
        {
            pages[i].Index = i;
            if (pages[i].UsedWidth > 0)
            {
                pages[i].Width = pages[i].UsedWidth;
            }
        }
        return pages;
    }

    private DanmakuRasterPage Draw(PageLayout page, List<Glyph> glyphs)
    {
        var length = page.Width * page.Height;
        var pixels = ArrayPool<uint>.Shared.Rent(length);
        try
        {
            pixels.AsSpan(0, length).Clear();
            fixed (uint* scan = pixels)
            {
                Check(GdipCreateBitmapFromScan0(page.Width, page.Height, page.Width * 4, 0x0026200A /* 32bppARGB */, (nint)scan, out var bitmap));
                try
                {
                    Check(GdipGetImageGraphicsContext(bitmap, out var graphics));
                    try
                    {
                        GdipSetSmoothingMode(graphics, 4 /* AntiAlias */);
                        GdipSetPixelOffsetMode(graphics, 4 /* Half */);
                        foreach (var index in page.Glyphs)
                        {
                            DrawGlyph(graphics, glyphs[index]);
                        }
                    }
                    finally
                    {
                        GdipDeleteGraphics(graphics);
                    }
                }
                finally
                {
                    GdipDisposeImage(bitmap);
                }
            }
            return new DanmakuRasterPage(EncodePng(pixels, page.Width, page.Height), page.Width, page.Height);
        }
        finally
        {
            ArrayPool<uint>.Shared.Return(pixels);
        }
    }

    private void DrawGlyph(nint graphics, Glyph glyph)
    {
        GdipResetWorldTransform(graphics);
        GdipSetClipRectI(graphics, glyph.X, glyph.Y, glyph.Width, glyph.Height, 0 /* CombineModeReplace */);
        GdipTranslateWorldTransform(graphics, glyph.X + glyph.OriginX, glyph.Y + glyph.OriginY, 0);

        var color = 0xFF000000 | (uint)glyph.Color;
        // Black text gets a white outline, as in the official player.
        GdipSetPenColor(_pen, glyph.Color == 0 ? 0xFFFFFFFF : 0xFF000000);
        GdipSetPenWidth(_pen, glyph.Border * 2);
        GdipDrawPath(graphics, _pen, glyph.Path);
        GdipSetSolidFillColor(_brush, color);
        GdipFillPath(graphics, _brush, glyph.Path);

        if (glyph.Frame is { Thickness: > 0 } f)
        {
            // Whole pixels: the frame is drawn without smoothing so that its lines stay sharp.
            GdipSetSmoothingMode(graphics, 3 /* None */);
            GdipFillRectangle(graphics, _brush, f.Left, f.Top, f.Right - f.Left, f.Thickness);
            GdipFillRectangle(graphics, _brush, f.Left, f.Bottom - f.Thickness, f.Right - f.Left, f.Thickness);
            GdipFillRectangle(graphics, _brush, f.Left, f.Top, f.Thickness, f.Bottom - f.Top);
            GdipFillRectangle(graphics, _brush, f.Right - f.Thickness, f.Top, f.Thickness, f.Bottom - f.Top);
            GdipSetSmoothingMode(graphics, 4 /* AntiAlias */);
        }
    }

    #region PNG

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary>Writes straight-alpha 0xAARRGGBB pixels as an RGBA PNG.</summary>
    private static byte[] EncodePng(uint[] pixels, int width, int height)
    {
        using var data = new MemoryStream(Math.Max(1024, width * height / 8));
        using (var zlib = new ZLibStream(data, CompressionLevel.Fastest, leaveOpen: true))
        {
            var row = ArrayPool<byte>.Shared.Rent(1 + (width * 4));
            try
            {
                row[0] = 0;
                var rgba = MemoryMarshal.Cast<byte, uint>(row.AsSpan(1, width * 4));
                for (var y = 0; y < height; y++)
                {
                    var source = pixels.AsSpan(y * width, width);
                    for (var x = 0; x < source.Length; x++)
                    {
                        var p = source[x];
                        rgba[x] = (p & 0xFF00FF00) | ((p >> 16) & 0xFF) | ((p & 0xFF) << 16);
                    }
                    zlib.Write(row, 0, 1 + (width * 4));
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(row);
            }
        }

        var output = new MemoryStream((int)data.Length + 64);
        output.Write(PngSignature);
        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        header[8] = 8;  // bit depth
        header[9] = 6;  // RGBA
        header[10] = header[11] = header[12] = 0;
        WriteChunk(output, "IHDR"u8, header);
        WriteChunk(output, "IDAT"u8, data.GetBuffer().AsSpan(0, (int)data.Length));
        WriteChunk(output, "IEND"u8, default);
        return output.ToArray();
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(word, data.Length);
        output.Write(word);
        output.Write(type);
        output.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(word, ~Crc(Crc(0xFFFFFFFF, type), data));
        output.Write(word);
    }

    private static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }
        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            }
            table[n] = c;
        }
        return table;
    }

    #endregion

    private readonly record struct GlyphKey(string Text, int Color, double FontSize, bool Framed);

    private readonly record struct FrameRect(float Left, float Top, float Right, float Bottom, float Thickness);

    /// <summary>The outline of one distinct danmaku and its region in a page.</summary>
    private sealed class Glyph
    {
        public nint Path;
        public int Page;
        public int X;
        public int Y;
        public int Width;
        public int Height;

        /// <summary>Position of the path's origin (the top-left of the text cell) within the region.</summary>
        public int OriginX;
        public int OriginY;

        /// <summary>Horizontal centre of the ink, from the origin.</summary>
        public float InkCenter;
        public float Border;
        public double Scale;
        public int Color;
        public FrameRect Frame;
    }

    private sealed class PageLayout
    {
        public int Index;
        public int Width;
        public int UsedWidth;
        public int Height;
        public List<int> Glyphs { get; } = [];
    }

    #region GDI+

    private static void EnsureStarted()
    {
        lock (StartupSync)
        {
            if (s_started)
            {
                return;
            }
            var input = new StartupInput { Version = 1 };
            Check(GdiplusStartup(out _, &input, 0));
            s_started = true;
        }
    }

    private static void Check(int status)
    {
        if (status != 0)
        {
            throw new InvalidOperationException($"GDI+ call failed with status {status}.");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInput
    {
        public uint Version;
        public nint DebugEventCallback;
        public int SuppressBackgroundThread;
        public int SuppressExternalCodecs;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectF
    {
        public float X;
        public float Y;
        public float Width;
        public float Height;
    }

    private const string Gdiplus = "gdiplus.dll";

    [LibraryImport(Gdiplus)]
    private static partial int GdiplusStartup(out nuint token, StartupInput* input, nint output);

    [LibraryImport(Gdiplus, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GdipCreateFontFamilyFromName(string name, nint collection, out nint family);

    [LibraryImport(Gdiplus)]
    private static partial int GdipGetGenericFontFamilySansSerif(out nint family);

    [LibraryImport(Gdiplus)]
    private static partial int GdipGetEmHeight(nint family, int style, out ushort emHeight);

    [LibraryImport(Gdiplus)]
    private static partial int GdipGetCellAscent(nint family, int style, out ushort cellAscent);

    [LibraryImport(Gdiplus)]
    private static partial int GdipStringFormatGetGenericTypographic(out nint format);

    [LibraryImport(Gdiplus)]
    private static partial int GdipCloneStringFormat(nint format, out nint clone);

    [LibraryImport(Gdiplus)]
    private static partial int GdipGetStringFormatFlags(nint format, out int flags);

    [LibraryImport(Gdiplus)]
    private static partial int GdipSetStringFormatFlags(nint format, int flags);

    [LibraryImport(Gdiplus)]
    private static partial int GdipDeleteStringFormat(nint format);

    [LibraryImport(Gdiplus)]
    private static partial int GdipCreatePath(int fillMode, out nint path);

    [LibraryImport(Gdiplus)]
    private static partial int GdipDeletePath(nint path);

    [LibraryImport(Gdiplus)]
    private static partial int GdipAddPathString(
        nint path, char* text, int length, nint family, int style, float emSize, RectF* layout, nint format);

    [LibraryImport(Gdiplus)]
    private static partial int GdipGetPathWorldBounds(nint path, RectF* bounds, nint matrix, nint pen);

    [LibraryImport(Gdiplus)]
    private static partial int GdipCreateBitmapFromScan0(int width, int height, int stride, int format, nint scan0, out nint bitmap);

    [LibraryImport(Gdiplus)]
    private static partial int GdipDisposeImage(nint image);

    [LibraryImport(Gdiplus)]
    private static partial int GdipGetImageGraphicsContext(nint image, out nint graphics);

    [LibraryImport(Gdiplus)]
    private static partial int GdipDeleteGraphics(nint graphics);

    [LibraryImport(Gdiplus)]
    private static partial int GdipSetSmoothingMode(nint graphics, int mode);

    [LibraryImport(Gdiplus)]
    private static partial int GdipSetPixelOffsetMode(nint graphics, int mode);

    [LibraryImport(Gdiplus)]
    private static partial int GdipResetWorldTransform(nint graphics);

    [LibraryImport(Gdiplus)]
    private static partial int GdipTranslateWorldTransform(nint graphics, float dx, float dy, int order);

    [LibraryImport(Gdiplus)]
    private static partial int GdipSetClipRectI(nint graphics, int x, int y, int width, int height, int combineMode);

    [LibraryImport(Gdiplus)]
    private static partial int GdipCreateSolidFill(uint color, out nint brush);

    [LibraryImport(Gdiplus)]
    private static partial int GdipSetSolidFillColor(nint brush, uint color);

    [LibraryImport(Gdiplus)]
    private static partial int GdipDeleteBrush(nint brush);

    [LibraryImport(Gdiplus)]
    private static partial int GdipCreatePen1(uint color, float width, int unit, out nint pen);

    [LibraryImport(Gdiplus)]
    private static partial int GdipSetPenLineJoin(nint pen, int lineJoin);

    [LibraryImport(Gdiplus)]
    private static partial int GdipSetPenColor(nint pen, uint color);

    [LibraryImport(Gdiplus)]
    private static partial int GdipSetPenWidth(nint pen, float width);

    [LibraryImport(Gdiplus)]
    private static partial int GdipDeletePen(nint pen);

    [LibraryImport(Gdiplus)]
    private static partial int GdipDrawPath(nint graphics, nint pen, nint path);

    [LibraryImport(Gdiplus)]
    private static partial int GdipFillPath(nint graphics, nint brush, nint path);

    [LibraryImport(Gdiplus)]
    private static partial int GdipFillRectangle(nint graphics, nint brush, float x, float y, float width, float height);

    #endregion
}
