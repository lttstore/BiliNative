namespace BiliNative.Download.Internal;

/// <summary>User-facing reasons of <see cref="DownloadState.Error"/>.</summary>
internal static class FailureMessages
{
    public const string Network = "网络连接失败";
    public const string PlayUrl = "视频地址获取失败";
    public const string DiskFull = "磁盘空间不足";
    public const string Write = "文件写入失败";
    public const string Transcode = "转码失败";
    public const string Unsupported = "暂不支持下载该视频";
    public const string NoAudio = "该视频没有独立音频流";
}

/// <summary>A job failed for good; <see cref="Exception.Message"/> is the short user-facing reason.</summary>
internal sealed class DownloadFailure : Exception
{
    public DownloadFailure(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }

    /// <summary>Maps a local file-system failure to the disk-full or write-failed message.</summary>
    public static DownloadFailure FromIo(Exception ex) =>
        new(IsDiskFull(ex) ? FailureMessages.DiskFull : FailureMessages.Write, ex);

    public static bool IsDiskFull(Exception ex)
    {
        // ERROR_HANDLE_DISK_FULL (39) and ERROR_DISK_FULL (112).
        var hresult = unchecked((uint)ex.HResult);
        return ex is IOException && hresult >> 16 == 0x8007 && (hresult & 0xFFFF) is 39 or 112;
    }
}

/// <summary>The current streams must be resolved again (the stream identity vanished or its size changed).</summary>
internal sealed class TransferRestartException : Exception
{
    public TransferRestartException(string message)
        : base(message)
    {
    }
}
