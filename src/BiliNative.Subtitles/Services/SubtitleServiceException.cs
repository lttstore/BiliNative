namespace BiliNative.Subtitles.Services;

/// <summary>Why a request to a recognition or translation service failed.</summary>
public enum ServiceErrorKind
{
    /// <summary>The service or the network could not be reached.</summary>
    Network,

    /// <summary>No response within the request timeout.</summary>
    Timeout,

    /// <summary>The API key was rejected (401/403).</summary>
    Unauthorized,

    /// <summary>The account has no quota or credit left (402, DeepL 456, OpenAI <c>insufficient_quota</c>, Gemini <c>quota_exceeded</c>).</summary>
    QuotaExhausted,

    /// <summary>Too many requests (429 without a quota cause); retried after a delay.</summary>
    RateLimited,

    /// <summary>The endpoint path or model does not exist (404).</summary>
    NotFound,

    /// <summary>The request was rejected as invalid (other 4xx).</summary>
    BadRequest,

    /// <summary>The service failed or is overloaded (408, 5xx, 529).</summary>
    Server,

    /// <summary>The response could not be understood.</summary>
    InvalidResponse,

    /// <summary>The transcription has no timestamps, so no subtitles can be made from it.</summary>
    NoTimestamps,

    /// <summary>The settings are incomplete or invalid (no key, malformed address).</summary>
    Configuration,
}

/// <summary>A failed call to a recognition or translation service. Messages never contain the API key.</summary>
public sealed class SubtitleServiceException(ServiceErrorKind kind, string message, int? statusCode = null, TimeSpan? retryAfter = null, Exception? inner = null)
    : Exception(message, inner)
{
    public ServiceErrorKind Kind { get; } = kind;

    /// <summary>HTTP status of the response; null when none was received.</summary>
    public int? StatusCode { get; } = statusCode;

    /// <summary>Delay the service asked for (<c>Retry-After</c> or an equivalent in the body).</summary>
    public TimeSpan? RetryAfter { get; } = retryAfter;

    /// <summary>Whether trying again later can succeed without changing the settings.</summary>
    public bool IsTransient => Kind is ServiceErrorKind.Network or ServiceErrorKind.Timeout or ServiceErrorKind.RateLimited
        or ServiceErrorKind.Server or ServiceErrorKind.InvalidResponse;
}
