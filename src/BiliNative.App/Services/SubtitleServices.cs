using BiliNative.Subtitles.Cache;
using BiliNative.Subtitles.Recognition;
using BiliNative.Subtitles.Security;
using BiliNative.Subtitles.Services;
using BiliNative.Subtitles.Translation;

namespace BiliNative.App.Services;

/// <summary>
/// App-wide parts of automatic subtitles: the encrypted key store, the cache, the HTTP client for the services and
/// the construction of recognizers and translators from <see cref="SubtitleSettings"/>.
/// </summary>
internal static class SubtitleServices
{
    private static readonly string DataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BiliNative");

    /// <summary>API keys, DPAPI-encrypted in %LOCALAPPDATA%\BiliNative\credentials.bin.</summary>
    public static CredentialStore Credentials { get; } = new(Path.Combine(DataDirectory, "credentials.bin"));

    /// <summary>Recognised and translated subtitles in %LOCALAPPDATA%\BiliNative\cache\subtitles.</summary>
    public static SubtitleCache Cache { get; } = new(
        Path.Combine(DataDirectory, "cache", "subtitles"), (long)AppSettings.Current.Subtitles.CacheLimitMb * 1024 * 1024);

    /// <summary>
    /// Client for the recognition and translation services. It has no base address: every request goes to the address
    /// the user configured. Timeouts are applied per request.
    /// </summary>
    public static HttpClient Http { get; } = new() { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Raised on the UI thread after subtitle settings or keys change.</summary>
    public static event Action? SettingsChanged;

    public static SubtitleSettings Settings => AppSettings.Current.Subtitles;

    /// <summary>Saves the settings and tells open players.</summary>
    public static void NotifyChanged()
    {
        Cache.MaxBytes = (long)Settings.CacheLimitMb * 1024 * 1024;
        AppSettings.Current.Save();
        SettingsChanged?.Invoke();
    }

    #region Keys

    public static string RecognitionKeyName(SubtitleSettings settings) => settings.RecognitionProvider switch
    {
        SubtitleSettings.RecognitionDeepgram => "recognition.deepgram",
        SubtitleSettings.RecognitionGemini => "recognition.gemini",
        _ => "recognition.openai." + settings.OpenAiPreset,
    };

    public static string TranslationKeyName(SubtitleSettings settings) => "translation." + settings.TranslationProvider;

    public static bool RecognitionNeedsKey(SubtitleSettings settings) =>
        settings.RecognitionProvider != SubtitleSettings.RecognitionOpenAi || TranscriptionPreset.Find(settings.OpenAiPreset).KeyRequired;

    /// <summary>Whether recognition is on and has what it needs to run.</summary>
    public static bool IsRecognitionReady(SubtitleSettings settings) =>
        settings.RecognitionEnabled && (!RecognitionNeedsKey(settings) || Credentials.Has(RecognitionKeyName(settings)));

    #endregion

    #region Construction

    /// <summary>The recognizer the settings describe. Throws <see cref="SubtitleServiceException"/> when they are incomplete.</summary>
    public static ISpeechRecognizer CreateRecognizer(SubtitleSettings settings)
    {
        var key = Credentials.Get(RecognitionKeyName(settings));
        var language = settings.SourceLanguage == "auto" ? null : settings.SourceLanguage;
        if (settings.RecognitionProvider == SubtitleSettings.RecognitionDeepgram)
        {
            return new DeepgramRecognizer(Http, new DeepgramOptions
            {
                Endpoint = settings.DeepgramEndpoint,
                ApiKey = key ?? string.Empty,
                Model = settings.DeepgramModel,
                Language = language,
            });
        }

        if (settings.RecognitionProvider == SubtitleSettings.RecognitionGemini)
        {
            return new GeminiRecognizer(Http, new GeminiTranscriptionOptions
            {
                Endpoint = settings.GeminiRecognitionEndpoint,
                ApiKey = key ?? string.Empty,
                Model = settings.GeminiRecognitionModel,
                Language = language,
            });
        }

        if (RecognitionNeedsKey(settings) && string.IsNullOrWhiteSpace(key))
        {
            throw new SubtitleServiceException(ServiceErrorKind.Configuration, "No API key is set.");
        }

        if (string.IsNullOrWhiteSpace(settings.OpenAiEndpoint))
        {
            throw new SubtitleServiceException(ServiceErrorKind.Configuration, "No service address is set.");
        }

        return new OpenAiTranscriptionRecognizer(Http, new OpenAiTranscriptionOptions
        {
            Endpoint = settings.OpenAiEndpoint,
            ApiKey = key,
            Model = settings.OpenAiModel,
            Language = language,
        });
    }

    /// <summary>The translator the settings describe. Throws <see cref="SubtitleServiceException"/> when they are incomplete.</summary>
    public static ITranslator CreateTranslator(SubtitleSettings settings)
    {
        var key = Credentials.Get(TranslationKeyName(settings)) ?? string.Empty;
        return settings.TranslationProvider switch
        {
            SubtitleSettings.TranslationOpenAi => new OpenAiChatTranslator(Http, Model(settings.OpenAiChatEndpoint, settings.OpenAiChatModel)),
            SubtitleSettings.TranslationAnthropic => new AnthropicTranslator(Http, Model(settings.AnthropicEndpoint, settings.AnthropicModel)),
            SubtitleSettings.TranslationGemini => new GeminiTranslator(Http, Model(settings.GeminiEndpoint, settings.GeminiModel)),
            _ => new DeepLTranslator(Http, new DeepLOptions { ApiKey = key, Endpoint = settings.DeepLEndpoint }),
        };

        LanguageModelOptions Model(string? endpoint, string model) => new() { Endpoint = endpoint, ApiKey = key, Model = model };
    }

    #endregion

    #region Messages

    /// <summary>A short Chinese description of a failure for the settings page and the player.</summary>
    public static string Describe(SubtitleServiceException error) => error.Kind switch
    {
        ServiceErrorKind.Unauthorized => "API Key 无效或没有权限",
        ServiceErrorKind.QuotaExhausted => "额度已用完",
        ServiceErrorKind.RateLimited => "请求过于频繁",
        ServiceErrorKind.NotFound => "接口地址或模型名称不存在",
        ServiceErrorKind.BadRequest => "请求被服务拒绝",
        ServiceErrorKind.Server => "服务暂时不可用",
        ServiceErrorKind.Network => "无法连接到服务",
        ServiceErrorKind.Timeout => "服务响应超时",
        ServiceErrorKind.InvalidResponse => "服务返回了无法识别的内容",
        ServiceErrorKind.NoTimestamps => "该服务不返回时间戳，无法生成字幕",
        _ => "设置不完整，请检查接口地址、API Key 和模型",
    };

    /// <summary><see cref="Describe"/> followed by the service's own message, which carries no key.</summary>
    public static string DescribeWithDetail(SubtitleServiceException error) =>
        error.Kind == ServiceErrorKind.Configuration || string.IsNullOrWhiteSpace(error.Message)
            ? Describe(error)
            : $"{Describe(error)}（{error.Message}）";

    #endregion
}
