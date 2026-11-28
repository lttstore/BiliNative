namespace BiliNative.Media;

/// <summary>Descriptive tags written into exported files (MP4 <c>udta/meta/ilst</c>, MP3 ID3v2).</summary>
public sealed record MediaTags
{
    public string? Title { get; init; }

    public string? Artist { get; init; }

    public string? Album { get; init; }

    public string? Comment { get; init; }

    /// <summary>Cover image as JPEG or PNG bytes; the format is detected from the data.</summary>
    public byte[]? Cover { get; init; }
}
