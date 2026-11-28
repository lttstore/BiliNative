using System.Buffers.Binary;
using System.Text;

namespace BiliNative.Media.Internal;

/// <summary>Builds ID3v2.3 tags (UTF-16 text with BOM) and places them in front of MP3 audio data.</summary>
internal static class Id3v2Tag
{
    private const int HeaderLength = 10;
    private const byte EncodingLatin1 = 0;
    private const byte EncodingUtf16 = 1;
    private const byte PictureTypeFrontCover = 3;

    /// <summary>The largest tag body a 28-bit synchsafe size can describe.</summary>
    private const int MaxTagSize = (1 << 28) - 1;

    /// <summary>
    /// Writes <paramref name="tags"/> followed by the audio of <paramref name="mp3Path"/> to <paramref name="destinationPath"/>;
    /// an ID3v2 tag already at the start of the source is dropped.
    /// </summary>
    public static async Task WriteTaggedFileAsync(string mp3Path, string destinationPath, MediaTags? tags, CancellationToken cancellationToken)
    {
        await using var source = new FileStream(mp3Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        source.Position = await GetAudioStartAsync(source, cancellationToken).ConfigureAwait(false);

        await using var destination = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024, FileOptions.Asynchronous);
        var tag = Build(tags);
        if (tag.Length > 0)
        {
            await destination.WriteAsync(tag, cancellationToken).ConfigureAwait(false);
        }

        await source.CopyToAsync(destination, 1024 * 1024, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Offset of the first byte after any leading ID3v2 tag.</summary>
    private static async Task<long> GetAudioStartAsync(FileStream stream, CancellationToken cancellationToken)
    {
        var header = new byte[HeaderLength];
        stream.Position = 0;
        var read = await stream.ReadAtLeastAsync(header, HeaderLength, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
        if (read < HeaderLength || header[0] != 'I' || header[1] != 'D' || header[2] != '3')
        {
            return 0;
        }

        var size = (header[6] & 0x7F) << 21 | (header[7] & 0x7F) << 14 | (header[8] & 0x7F) << 7 | (header[9] & 0x7F);
        var hasFooter = header[3] >= 4 && (header[5] & 0x10) != 0;
        return Math.Min(stream.Length, HeaderLength + (long)size + (hasFooter ? HeaderLength : 0));
    }

    /// <summary>The complete tag (header and frames), or an empty array when there is nothing to write.</summary>
    public static byte[] Build(MediaTags? tags)
    {
        if (tags is null)
        {
            return [];
        }

        var frames = new MemoryStream();
        WriteTextFrame(frames, "TIT2", tags.Title);
        WriteTextFrame(frames, "TPE1", tags.Artist);
        WriteTextFrame(frames, "TALB", tags.Album);
        if (!string.IsNullOrEmpty(tags.Comment))
        {
            var body = new MemoryStream();
            body.WriteByte(EncodingUtf16);
            body.Write("chi"u8);
            WriteUtf16(body, string.Empty, terminate: true);
            WriteUtf16(body, tags.Comment, terminate: false);
            WriteFrame(frames, "COMM", body.ToArray());
        }

        if (tags.Cover is { } cover && CoverImage.Detect(cover) is var format && format != CoverFormat.Unknown)
        {
            var body = new MemoryStream(cover.Length + 32);
            body.WriteByte(EncodingLatin1);
            body.Write(format == CoverFormat.Png ? "image/png"u8 : "image/jpeg"u8);
            body.WriteByte(0);
            body.WriteByte(PictureTypeFrontCover);
            body.WriteByte(0);
            body.Write(cover);
            WriteFrame(frames, "APIC", body.ToArray());
        }

        if (frames.Length == 0)
        {
            return [];
        }

        if (frames.Length > MaxTagSize)
        {
            throw new ArgumentException("The tags are too large for an ID3v2 tag.", nameof(tags));
        }

        var size = (int)frames.Length;
        var tag = new byte[HeaderLength + size];
        "ID3"u8.CopyTo(tag);
        tag[3] = 3;
        tag[4] = 0;
        tag[5] = 0;
        tag[6] = (byte)((size >> 21) & 0x7F);
        tag[7] = (byte)((size >> 14) & 0x7F);
        tag[8] = (byte)((size >> 7) & 0x7F);
        tag[9] = (byte)(size & 0x7F);
        frames.GetBuffer().AsSpan(0, size).CopyTo(tag.AsSpan(HeaderLength));
        return tag;
    }

    private static void WriteTextFrame(MemoryStream frames, string id, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        var body = new MemoryStream();
        body.WriteByte(EncodingUtf16);
        WriteUtf16(body, value, terminate: false);
        WriteFrame(frames, id, body.ToArray());
    }

    private static void WriteUtf16(MemoryStream stream, string value, bool terminate)
    {
        stream.WriteByte(0xFF);
        stream.WriteByte(0xFE);
        stream.Write(Encoding.Unicode.GetBytes(value));
        if (terminate)
        {
            stream.WriteByte(0);
            stream.WriteByte(0);
        }
    }

    private static void WriteFrame(MemoryStream frames, string id, byte[] body)
    {
        Span<byte> header = stackalloc byte[HeaderLength];
        Encoding.ASCII.GetBytes(id, header);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], (uint)body.Length);
        frames.Write(header);
        frames.Write(body);
    }
}
