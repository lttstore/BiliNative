namespace BiliNative.Subtitles.Translation;

/// <summary>A target language of subtitle translation.</summary>
/// <param name="Code">Stored identifier (BCP-47).</param>
/// <param name="DisplayName">Name shown in the settings.</param>
/// <param name="PromptName">English name used in language-model prompts.</param>
/// <param name="DeepLCode">DeepL <c>target_lang</c> value.</param>
public sealed record TranslationLanguage(string Code, string DisplayName, string PromptName, string DeepLCode)
{
    public static IReadOnlyList<TranslationLanguage> All { get; } =
    [
        new("zh-Hans", "简体中文", "Simplified Chinese", "ZH-HANS"),
        new("zh-Hant", "繁體中文", "Traditional Chinese", "ZH-HANT"),
        new("en", "English", "English", "EN-US"),
        new("ja", "日本語", "Japanese", "JA"),
        new("ko", "한국어", "Korean", "KO"),
        new("fr", "Français", "French", "FR"),
        new("de", "Deutsch", "German", "DE"),
        new("es", "Español", "Spanish", "ES"),
        new("ru", "Русский", "Russian", "RU"),
    ];

    /// <summary>The language with <paramref name="code"/>, or Simplified Chinese.</summary>
    public static TranslationLanguage Find(string? code) =>
        All.FirstOrDefault(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase)) ?? All[0];
}
