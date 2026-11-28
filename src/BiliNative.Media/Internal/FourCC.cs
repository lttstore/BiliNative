using System.Buffers.Binary;

namespace BiliNative.Media.Internal;

/// <summary>Four-character box types as big-endian 32-bit values.</summary>
internal static class FourCC
{
    public const uint Ftyp = 0x66747970;
    public const uint Styp = 0x73747970;
    public const uint Moov = 0x6D6F6F76;
    public const uint Moof = 0x6D6F6F66;
    public const uint Mdat = 0x6D646174;
    public const uint Mvhd = 0x6D766864;
    public const uint Trak = 0x7472616B;
    public const uint Tkhd = 0x746B6864;
    public const uint Edts = 0x65647473;
    public const uint Elst = 0x656C7374;
    public const uint Mdia = 0x6D646961;
    public const uint Mdhd = 0x6D646864;
    public const uint Hdlr = 0x68646C72;
    public const uint Minf = 0x6D696E66;
    public const uint Stbl = 0x7374626C;
    public const uint Stsd = 0x73747364;
    public const uint Stts = 0x73747473;
    public const uint Ctts = 0x63747473;
    public const uint Stss = 0x73747373;
    public const uint Stsc = 0x73747363;
    public const uint Stsz = 0x7374737A;
    public const uint Stz2 = 0x73747A32;
    public const uint Stco = 0x7374636F;
    public const uint Co64 = 0x636F3634;
    public const uint Mvex = 0x6D766578;
    public const uint Trex = 0x74726578;
    public const uint Traf = 0x74726166;
    public const uint Tfhd = 0x74666864;
    public const uint Tfdt = 0x74666474;
    public const uint Trun = 0x7472756E;
    public const uint Udta = 0x75647461;
    public const uint Meta = 0x6D657461;
    public const uint Ilst = 0x696C7374;
    public const uint Data = 0x64617461;
    public const uint Covr = 0x636F7672;
    public const uint Uuid = 0x75756964;

    /// <summary><c>©nam</c>.</summary>
    public const uint Name = 0xA96E616D;

    /// <summary><c>©ART</c>.</summary>
    public const uint Artist = 0xA9415254;

    /// <summary><c>©alb</c>.</summary>
    public const uint Album = 0xA9616C62;

    /// <summary><c>©cmt</c>.</summary>
    public const uint Comment = 0xA9636D74;

    public static uint Parse(string text)
    {
        if (text.Length != 4)
        {
            throw new ArgumentException("A four-character code needs exactly four characters.", nameof(text));
        }

        return ((uint)(byte)text[0] << 24) | ((uint)(byte)text[1] << 16) | ((uint)(byte)text[2] << 8) | (byte)text[3];
    }

    public static string ToString(uint type)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, type);
        Span<char> chars = stackalloc char[4];
        for (var i = 0; i < 4; i++)
        {
            chars[i] = bytes[i] is >= 0x20 and < 0x7F ? (char)bytes[i] : '?';
        }

        return new string(chars);
    }
}
