namespace BiliNative.Media.Internal;

internal enum CoverFormat
{
    Unknown,
    Jpeg,
    Png,
}

/// <summary>Detects the cover image format from its leading bytes.</summary>
internal static class CoverImage
{
    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static CoverFormat Detect(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
        {
            return CoverFormat.Jpeg;
        }

        if (data.StartsWith(PngSignature))
        {
            return CoverFormat.Png;
        }

        return CoverFormat.Unknown;
    }
}
