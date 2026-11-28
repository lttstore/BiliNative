namespace BiliNative.Media;

/// <summary>An input file is not in the expected container format or uses an unsupported layout.</summary>
public sealed class MediaFormatException : Exception
{
    public MediaFormatException(string message)
        : base(message)
    {
    }

    public MediaFormatException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
