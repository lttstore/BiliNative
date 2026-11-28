using System.Text.Json;
using BiliNative.Subtitles.Services;

namespace BiliNative.Subtitles.Translation;

/// <summary>Settings of a language-model translation service; the address can point at the vendor or any compatible gateway.</summary>
public sealed record LanguageModelOptions
{
    /// <summary>Base address; null uses the vendor's own.</summary>
    public string? Endpoint { get; init; }

    public required string ApiKey { get; init; }

    public required string Model { get; init; }

    public int RequestsPerMinute { get; init; } = 30;

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(90);
}

/// <summary>Common part of the chat-style translators: the prompt, batching and the reply format.</summary>
public abstract class LanguageModelTranslator : ITranslator
{
    private const int BatchSize = 40;

    private protected LanguageModelTranslator(HttpClient http, LanguageModelOptions options, string defaultEndpoint, string vendor)
    {
        Http = http;
        Options = options;
        Key = ServiceHttp.RequireKey(options.ApiKey);
        if (string.IsNullOrWhiteSpace(options.Model))
        {
            throw new SubtitleServiceException(ServiceErrorKind.Configuration, "No model is set.");
        }

        Model = options.Model.Trim();
        BaseAddress = ServiceHttp.ParseEndpoint(options.Endpoint, defaultEndpoint);
        CacheKey = $"{vendor}|{BaseAddress.GetLeftPart(UriPartial.Path).TrimEnd('/')}|{Model}";
    }

    private protected HttpClient Http { get; }

    private protected LanguageModelOptions Options { get; }

    private protected string Key { get; }

    private protected string Model { get; }

    public Uri BaseAddress { get; }

    public string CacheKey { get; }

    public int RequestsPerMinute => Options.RequestsPerMinute;

    public int MaxBatchSize => BatchSize;

    public async Task<IReadOnlyList<string>> TranslateAsync(
        IReadOnlyList<string> lines, IReadOnlyList<string> context, TranslationLanguage target, CancellationToken cancellationToken)
    {
        var reply = await CompleteAsync(TranslationPrompt.SystemText(target), TranslationPrompt.UserText(lines, context), cancellationToken).ConfigureAwait(false);
        return TranslationPrompt.ParseReply(reply, lines.Count);
    }

    public async Task TestAsync(CancellationToken cancellationToken)
    {
        var target = TranslationLanguage.Find("zh-Hans");
        var reply = await CompleteAsync(TranslationPrompt.SystemText(target), TranslationPrompt.UserText(["Hello."], []), cancellationToken).ConfigureAwait(false);
        TranslationPrompt.ParseReply(reply, 1);
    }

    /// <summary>Sends one system + user exchange and returns the model's text.</summary>
    private protected abstract Task<string?> CompleteAsync(string system, string user, CancellationToken cancellationToken);

    private protected async Task<JsonDocument> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        await ServiceHttp.SendForJsonAsync(Http, request, Key, Options.Timeout, cancellationToken).ConfigureAwait(false);

    /// <summary>The base address with <paramref name="path"/> appended unless the address already ends with it.</summary>
    private protected Uri Resolve(string path)
    {
        var current = BaseAddress.AbsolutePath.TrimEnd('/');
        return current.EndsWith("/" + path, StringComparison.OrdinalIgnoreCase) ? BaseAddress : ServiceHttp.Combine(BaseAddress, path);
    }
}
