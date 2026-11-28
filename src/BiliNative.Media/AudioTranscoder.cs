using BiliNative.Media.Internal;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace BiliNative.Media;

/// <summary>Audio re-encoding with the encoders built into Windows (Media Foundation).</summary>
public static class AudioTranscoder
{
    /// <summary>Share of the reported progress taken by encoding; the rest covers writing the tagged file.</summary>
    private const double EncodeProgressShare = 0.95;

    /// <summary>
    /// Re-encodes an audio file Media Foundation can decode (for example the M4A written by
    /// <see cref="Mp4Remuxer"/>) to constant-bitrate MP3, then writes <paramref name="tags"/> as an ID3v2 tag.
    /// </summary>
    /// <param name="inputPath">Source audio file.</param>
    /// <param name="outputPath">MP3 file to create; an existing file is replaced.</param>
    /// <param name="tags">Tags to write; null writes none.</param>
    /// <param name="bitrate">Target bitrate in bits per second.</param>
    /// <param name="progress">Fraction transcoded, 0 to 1.</param>
    public static Task ToMp3Async(
        string inputPath,
        string outputPath,
        MediaTags? tags = null,
        int bitrate = 320_000,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(inputPath);
        ArgumentException.ThrowIfNullOrEmpty(outputPath);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bitrate);
        return Task.Run(() => TranscodeAsync(Path.GetFullPath(inputPath), Path.GetFullPath(outputPath), tags, bitrate, progress, cancellationToken), cancellationToken);
    }

    private static async Task TranscodeAsync(
        string inputPath,
        string outputPath,
        MediaTags? tags,
        int bitrate,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(outputPath) ?? throw new ArgumentException("The output path has no directory.", nameof(outputPath));
        var encodedName = Path.GetFileName(outputPath) + ".encode.tmp";
        var encodedPath = Path.Combine(directory, encodedName);
        var taggedPath = outputPath + ".tmp";
        try
        {
            var input = await StorageFile.GetFileFromPathAsync(inputPath).AsTask(cancellationToken).ConfigureAwait(false);
            var folder = await StorageFolder.GetFolderFromPathAsync(directory).AsTask(cancellationToken).ConfigureAwait(false);
            var encoded = await folder.CreateFileAsync(encodedName, CreationCollisionOption.ReplaceExisting).AsTask(cancellationToken).ConfigureAwait(false);

            var source = await MediaEncodingProfile.CreateFromFileAsync(input).AsTask(cancellationToken).ConfigureAwait(false);
            var sourceAudio = source.Audio ?? throw new MediaFormatException($"'{inputPath}' has no audio stream Windows can decode.");
            var profile = MediaEncodingProfile.CreateMp3(AudioEncodingQuality.High);
            profile.Audio.Bitrate = (uint)bitrate;
            profile.Audio.SampleRate = sourceAudio.SampleRate is 32000 or 44100 or 48000 ? sourceAudio.SampleRate : 44100;
            profile.Audio.ChannelCount = Math.Clamp(sourceAudio.ChannelCount, 1u, 2u);

            var transcoder = new MediaTranscoder();
            var prepared = await transcoder.PrepareFileTranscodeAsync(input, encoded, profile).AsTask(cancellationToken).ConfigureAwait(false);
            if (!prepared.CanTranscode)
            {
                throw new MediaFormatException($"Windows cannot transcode '{inputPath}' to MP3: {prepared.FailureReason}.");
            }

            var encodeProgress = progress is null ? null : new PercentProgress(progress, EncodeProgressShare);
            await prepared.TranscodeAsync().AsTask(cancellationToken, encodeProgress).ConfigureAwait(false);

            await Id3v2Tag.WriteTaggedFileAsync(encodedPath, taggedPath, tags, cancellationToken).ConfigureAwait(false);
            File.Move(taggedPath, outputPath, overwrite: true);
            progress?.Report(1);
        }
        catch
        {
            TryDelete(taggedPath);
            throw;
        }
        finally
        {
            TryDelete(encodedPath);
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

    /// <summary>Maps the transcoder's 0-100 percentage onto a share of the caller's 0-1 progress, on the reporting thread.</summary>
    private sealed class PercentProgress(IProgress<double> target, double share) : IProgress<double>
    {
        public void Report(double value) => target.Report(Math.Clamp(value / 100, 0, 1) * share);
    }
}
