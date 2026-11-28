using BiliNative.Media.Internal;

namespace BiliNative.Media;

/// <summary>File type of a remuxed MP4: decides the <c>ftyp</c> brands.</summary>
public enum Mp4Brand
{
    /// <summary>Video file (<c>.mp4</c>).</summary>
    Video,

    /// <summary>Audio-only file (<c>.m4a</c>).</summary>
    Audio,
}

/// <summary>Stream-copy remuxing of DASH fragmented MP4 into progressive MP4.</summary>
public static class Mp4Remuxer
{
    /// <summary>
    /// Joins the tracks of fragmented MP4 inputs (one track each, such as a DASH <c>video.m4s</c> and <c>audio.m4s</c>)
    /// into one progressive MP4 with the <c>moov</c> box first. Samples are copied unchanged; nothing is re-encoded.
    /// </summary>
    /// <param name="inputPaths">One or more fragmented MP4 files, each holding exactly one track.</param>
    /// <param name="outputPath">File to create; an existing file is replaced.</param>
    /// <param name="brand">Video (<c>.mp4</c>) or audio-only (<c>.m4a</c>) brands.</param>
    /// <param name="tags">Tags to write; null writes none.</param>
    /// <param name="progress">Fraction of sample data copied, 0 to 1.</param>
    /// <exception cref="MediaFormatException">An input is not a fragmented MP4 this remuxer supports.</exception>
    public static Task RemuxAsync(
        IReadOnlyList<string> inputPaths,
        string outputPath,
        Mp4Brand brand,
        MediaTags? tags = null,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inputPaths);
        ArgumentException.ThrowIfNullOrEmpty(outputPath);
        if (inputPaths.Count == 0)
        {
            throw new ArgumentException("At least one input file is required.", nameof(inputPaths));
        }

        return Task.Run(() => RemuxCoreAsync(inputPaths.ToArray(), outputPath, brand, tags, progress, cancellationToken), cancellationToken);
    }

    private static async Task RemuxCoreAsync(
        string[] inputPaths,
        string outputPath,
        Mp4Brand brand,
        MediaTags? tags,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var tracks = new SourceTrack[inputPaths.Length];
        for (var i = 0; i < inputPaths.Length; i++)
        {
            tracks[i] = FragmentedMp4Reader.Read(inputPaths[i], cancellationToken);
        }

        var fullPath = Path.GetFullPath(outputPath);
        var temporaryPath = fullPath + ".tmp";
        try
        {
            await ProgressiveMp4Writer.WriteAsync(tracks, temporaryPath, brand, tags, progress, cancellationToken).ConfigureAwait(false);
            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        catch
        {
            TryDelete(temporaryPath);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
