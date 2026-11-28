using System.Text.Json.Serialization;
using BiliNative.Subtitles.Recognition;
using BiliNative.Subtitles.Translation;

namespace BiliNative.App.Services;

/// <summary>
/// Automatic subtitles: speech recognition, translation, display and cache. API keys are not stored here but in
/// <see cref="SubtitleServices.Credentials"/>. Both features are off until the user turns them on.
/// </summary>
internal sealed class SubtitleSettings
{
    public const string RecognitionOpenAi = "openai";
    public const string RecognitionDeepgram = "deepgram";
    public const string RecognitionGemini = "gemini";

    public const string TranslationDeepL = "deepl";
    public const string TranslationOpenAi = "openai";
    public const string TranslationAnthropic = "anthropic";
    public const string TranslationGemini = "gemini";

    public const string DisplayOriginal = "original";
    public const string DisplayTranslation = "translation";
    public const string DisplayBilingual = "bilingual";

    public static readonly int[] CacheLimitsMb = [50, 200, 500, 1000];

    public bool RecognitionEnabled { get; set; }

    /// <summary><see cref="RecognitionOpenAi"/>, <see cref="RecognitionDeepgram"/> or <see cref="RecognitionGemini"/>.</summary>
    public string RecognitionProvider { get; set; } = RecognitionOpenAi;

    /// <summary>Id of the <see cref="TranscriptionPreset"/> the OpenAI-compatible fields were filled from.</summary>
    public string OpenAiPreset { get; set; } = TranscriptionPreset.All[0].Id;

    public string OpenAiEndpoint { get; set; } = TranscriptionPreset.All[0].Endpoint;

    public string OpenAiModel { get; set; } = TranscriptionPreset.All[0].Model;

    /// <summary>Deepgram base address; null uses the official one.</summary>
    public string? DeepgramEndpoint { get; set; }

    public string DeepgramModel { get; set; } = "nova-3";

    /// <summary>Gemini base address for transcription; null uses the official one.</summary>
    public string? GeminiRecognitionEndpoint { get; set; }

    public string GeminiRecognitionModel { get; set; } = GeminiTranscriptionOptions.DefaultModel;

    /// <summary>Language of the speech: "auto", "zh", "ja", "en" or "ko".</summary>
    public string SourceLanguage { get; set; } = "auto";

    public bool TranslationEnabled { get; set; }

    public string TranslationProvider { get; set; } = TranslationDeepL;

    /// <summary>DeepL base address; null picks the Free or Pro API from the key.</summary>
    public string? DeepLEndpoint { get; set; }

    public string? OpenAiChatEndpoint { get; set; }

    public string OpenAiChatModel { get; set; } = "gpt-5.6-luna";

    public string? AnthropicEndpoint { get; set; }

    public string AnthropicModel { get; set; } = "claude-haiku-5-5";

    public string? GeminiEndpoint { get; set; }

    public string GeminiModel { get; set; } = "gemini-3.5-flash-lite";

    /// <summary>A <see cref="TranslationLanguage.Code"/>.</summary>
    public string TargetLanguage { get; set; } = "zh-Hans";

    public string DisplayMode { get; set; } = DisplayBilingual;

    /// <summary>Text size: "small", "medium", "large" or "xlarge".</summary>
    public string FontSize { get; set; } = "medium";

    /// <summary>Height above the bottom of the picture: "low", "middle" or "high".</summary>
    public string Position { get; set; } = "low";

    /// <summary>"shadow" (text with a dark shadow) or "box" (translucent dark box).</summary>
    public string Background { get; set; } = "shadow";

    public int CacheLimitMb { get; set; } = 200;

    /// <summary>Whether lines are translated for display: translation is on and the display uses it.</summary>
    [JsonIgnore]
    public bool ShowsTranslation => TranslationEnabled && DisplayMode != DisplayOriginal;

    /// <summary>Replaces unknown or hand-edited values with defaults.</summary>
    internal void Normalize()
    {
        RecognitionProvider = RecognitionProvider is RecognitionOpenAi or RecognitionDeepgram or RecognitionGemini ? RecognitionProvider : RecognitionOpenAi;
        OpenAiPreset = TranscriptionPreset.Find(OpenAiPreset).Id;
        OpenAiEndpoint ??= string.Empty;
        OpenAiModel ??= string.Empty;
        DeepgramModel = string.IsNullOrWhiteSpace(DeepgramModel) ? "nova-3" : DeepgramModel.Trim();
        GeminiRecognitionModel = string.IsNullOrWhiteSpace(GeminiRecognitionModel) ? GeminiTranscriptionOptions.DefaultModel : GeminiRecognitionModel.Trim();
        SourceLanguage = SourceLanguage is "auto" or "zh" or "ja" or "en" or "ko" ? SourceLanguage : "auto";
        TranslationProvider = TranslationProvider is TranslationDeepL or TranslationOpenAi or TranslationAnthropic or TranslationGemini
            ? TranslationProvider
            : TranslationDeepL;
        OpenAiChatModel ??= string.Empty;
        AnthropicModel ??= string.Empty;
        GeminiModel ??= string.Empty;
        TargetLanguage = TranslationLanguage.Find(TargetLanguage).Code;
        DisplayMode = DisplayMode is DisplayOriginal or DisplayTranslation or DisplayBilingual ? DisplayMode : DisplayBilingual;
        FontSize = FontSize is "small" or "medium" or "large" or "xlarge" ? FontSize : "medium";
        Position = Position is "low" or "middle" or "high" ? Position : "low";
        Background = Background is "shadow" or "box" ? Background : "shadow";
        CacheLimitMb = CacheLimitsMb.Contains(CacheLimitMb) ? CacheLimitMb : 200;
    }
}

/// <summary>A ready-made OpenAI-compatible transcription service.</summary>
/// <param name="KeyRequired">Whether the service rejects requests without an API key.</param>
/// <param name="Hint">One line on how to get access, shown under the fields.</param>
internal sealed record TranscriptionPreset(string Id, string Name, string Endpoint, string Model, bool KeyRequired, string Hint)
{
    public static IReadOnlyList<TranscriptionPreset> All { get; } =
    [
        new("groq", "Groq", "https://api.groq.com/openai/v1", "whisper-large-v3-turbo", true,
            "在 console.groq.com 注册并创建 API Key，免费套餐即可使用；可选模型 whisper-large-v3-turbo、whisper-large-v3。"),
        new("openai", "OpenAI", "https://api.openai.com/v1", "whisper-1", true,
            "需要 OpenAI 账号与可用余额；带时间戳的转写只有 whisper-1 支持。"),
        new("selfhosted", "自建服务", "http://localhost:8000/v1", "Systran/faster-whisper-large-v3", false,
            "适用于 speaches（faster-whisper）等兼容服务；whisper.cpp 服务可填写 http://127.0.0.1:8080/inference。"),
        new("custom", "自定义", "", "", false,
            "可填写任意支持 /audio/transcriptions 且能返回 verbose_json 分段时间戳的接口。"),
    ];

    public static TranscriptionPreset Find(string? id) => All.FirstOrDefault(p => p.Id == id) ?? All[0];
}
