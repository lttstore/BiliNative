using System.Text;

namespace BiliNative.Media.Internal;

/// <summary>Writes iTunes-style metadata: <c>udta/meta</c> (handler <c>mdir</c>) with an <c>ilst</c> item list.</summary>
internal static class Mp4Metadata
{
    private const uint DataTypeUtf8 = 1;
    private const uint DataTypeJpeg = 13;
    private const uint DataTypePng = 14;

    private static readonly uint HandlerMdir = FourCC.Parse("mdir");
    private static readonly uint VendorAppl = FourCC.Parse("appl");

    /// <summary>Whether <paramref name="tags"/> produces any item; covers in unsupported formats are not written.</summary>
    public static bool HasItems(MediaTags? tags) =>
        tags is not null &&
        (!string.IsNullOrEmpty(tags.Title) || !string.IsNullOrEmpty(tags.Artist) || !string.IsNullOrEmpty(tags.Album) ||
         !string.IsNullOrEmpty(tags.Comment) || (tags.Cover is { } cover && CoverImage.Detect(cover) != CoverFormat.Unknown));

    public static void WriteUdta(BoxWriter writer, MediaTags tags)
    {
        writer.StartBox(FourCC.Udta);
        writer.StartFullBox(FourCC.Meta, 0, 0);

        writer.StartFullBox(FourCC.Hdlr, 0, 0);
        writer.WriteUInt32(0);
        writer.WriteUInt32(HandlerMdir);
        writer.WriteUInt32(VendorAppl);
        writer.WriteUInt32(0);
        writer.WriteUInt32(0);
        writer.WriteByte(0);
        writer.EndBox();

        writer.StartBox(FourCC.Ilst);
        WriteText(writer, FourCC.Name, tags.Title);
        WriteText(writer, FourCC.Artist, tags.Artist);
        WriteText(writer, FourCC.Album, tags.Album);
        WriteText(writer, FourCC.Comment, tags.Comment);
        if (tags.Cover is { } cover)
        {
            var format = CoverImage.Detect(cover);
            if (format != CoverFormat.Unknown)
            {
                WriteItem(writer, FourCC.Covr, format == CoverFormat.Png ? DataTypePng : DataTypeJpeg, cover);
            }
        }

        writer.EndBox();
        writer.EndBox();
        writer.EndBox();
    }

    private static void WriteText(BoxWriter writer, uint type, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            WriteItem(writer, type, DataTypeUtf8, Encoding.UTF8.GetBytes(value));
        }
    }

    private static void WriteItem(BoxWriter writer, uint type, uint dataType, ReadOnlySpan<byte> value)
    {
        writer.StartBox(type);
        writer.StartBox(FourCC.Data);
        writer.WriteUInt32(dataType);
        writer.WriteUInt32(0);
        writer.WriteBytes(value);
        writer.EndBox();
        writer.EndBox();
    }
}
