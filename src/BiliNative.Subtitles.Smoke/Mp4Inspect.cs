using System.Buffers.Binary;
using System.Text;

namespace BiliNative.Subtitles.Smoke;

/// <summary>Reads the few facts of a progressive M4A the checks look at.</summary>
internal sealed record Mp4Facts(string MajorBrand, double Duration, bool HasEmptyEdit, long MdatPayload, byte[] Payload);

internal static class Mp4Inspect
{
    public static Mp4Facts Read(byte[] file)
    {
        var top = Children(file, 0, file.Length);
        var ftyp = top.First(b => b.Type == "ftyp");
        var brand = Encoding.ASCII.GetString(file, ftyp.Content, 4);
        var moov = top.First(b => b.Type == "moov");
        var trak = Children(file, moov.Content, moov.End).First(b => b.Type == "trak");
        var trakChildren = Children(file, trak.Content, trak.End);
        var mdia = trakChildren.First(b => b.Type == "mdia");
        var mdhd = Children(file, mdia.Content, mdia.End).First(b => b.Type == "mdhd");
        var version = file[mdhd.Content];
        var timescale = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(mdhd.Content + (version == 1 ? 20 : 12)));
        var duration = version == 1
            ? BinaryPrimitives.ReadUInt64BigEndian(file.AsSpan(mdhd.Content + 24))
            : BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(mdhd.Content + 16));

        var hasEmptyEdit = false;
        if (trakChildren.FirstOrDefault(b => b.Type == "edts") is { Type: not null } edts &&
            Children(file, edts.Content, edts.End).FirstOrDefault(b => b.Type == "elst") is { Type: not null } elst)
        {
            var elstVersion = file[elst.Content];
            var count = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(elst.Content + 4));
            var position = elst.Content + 8;
            for (var i = 0; i < count; i++)
            {
                var mediaTime = elstVersion == 1
                    ? BinaryPrimitives.ReadInt64BigEndian(file.AsSpan(position + 8))
                    : BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(position + 4));
                hasEmptyEdit |= mediaTime == -1;
                position += elstVersion == 1 ? 20 : 12;
            }
        }

        var mdat = top.First(b => b.Type == "mdat");
        return new Mp4Facts(brand, (double)duration / timescale, hasEmptyEdit, mdat.End - mdat.Content, file[mdat.Content..mdat.End]);
    }

    private readonly record struct Box(string Type, int Content, int End);

    private static List<Box> Children(byte[] file, int start, int end)
    {
        var boxes = new List<Box>();
        var position = start;
        while (end - position >= 8)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(position));
            var type = Encoding.ASCII.GetString(file, position + 4, 4);
            var header = 8;
            if (size == 1)
            {
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(file.AsSpan(position + 8));
                header = 16;
            }
            else if (size == 0)
            {
                size = end - position;
            }

            boxes.Add(new Box(type, position + header, position + (int)size));
            position += (int)size;
        }

        return boxes;
    }
}
