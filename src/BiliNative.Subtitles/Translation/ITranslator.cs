namespace BiliNative.Subtitles.Translation;

/// <summary>Translates subtitle lines in batches.</summary>
public interface ITranslator
{
    /// <summary>Identifies the service, address and model for caching. Contains no credentials.</summary>
    string CacheKey { get; }

    int RequestsPerMinute { get; }

    /// <summary>Largest number of lines sent in one request.</summary>
    int MaxBatchSize { get; }

    /// <summary>
    /// Translates <paramref name="lines"/> into <paramref name="target"/>, returning exactly one translation per line in
    /// order. <paramref name="context"/> holds the lines spoken just before, for continuity; they are not translated.
    /// </summary>
    Task<IReadOnlyList<string>> TranslateAsync(
        IReadOnlyList<string> lines, IReadOnlyList<string> context, TranslationLanguage target, CancellationToken cancellationToken);

    /// <summary>Checks address, key and model with a minimal request. Throws <see cref="Services.SubtitleServiceException"/>.</summary>
    Task TestAsync(CancellationToken cancellationToken);
}
