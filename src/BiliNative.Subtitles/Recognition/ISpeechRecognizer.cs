namespace BiliNative.Subtitles.Recognition;

/// <summary>An encoded audio excerpt to transcribe.</summary>
/// <param name="FileName">File name sent with the upload; its extension tells the service the container.</param>
/// <param name="ContentType">MIME type of <paramref name="Data"/>.</param>
/// <param name="Duration">Length in seconds.</param>
public sealed record AudioClip(byte[] Data, string FileName, string ContentType, double Duration);

/// <summary>Speech-to-text service that returns timed segments.</summary>
public interface ISpeechRecognizer
{
    /// <summary>
    /// Identifies the service, address, model and language, so cached results are reused only for the same setup.
    /// Contains no credentials.
    /// </summary>
    string CacheKey { get; }

    /// <summary>Requests per minute this service is asked to handle at most.</summary>
    int RequestsPerMinute { get; }

    /// <summary>Transcribes <paramref name="clip"/>; cue times are relative to its start.</summary>
    Task<IReadOnlyList<SubtitleCue>> TranscribeAsync(AudioClip clip, CancellationToken cancellationToken);

    /// <summary>
    /// Checks address, key, model and response format by transcribing one second of generated silence
    /// (no media audio is sent). Throws <see cref="Services.SubtitleServiceException"/> on failure.
    /// </summary>
    Task TestAsync(CancellationToken cancellationToken);
}
