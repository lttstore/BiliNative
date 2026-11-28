using BiliNative.App.Services;
using BiliNative.Network;

namespace BiliNative.App.Pages.Space;

/// <summary>How the space page words failed requests.</summary>
internal static class SpaceErrors
{
    /// <summary>The user keeps this part of the space private (用户隐私设置未公开).</summary>
    public const int PrivacyCode = 53013;

    /// <summary>Risk control or rate limiting turned the request away; a later retry usually passes.</summary>
    public static bool IsThrottled(Exception ex) => ex is BiliApiException api
        && (api.IsRiskControl || api.Code is BiliErrorCodes.TooFrequent or BiliErrorCodes.RateLimited);

    /// <summary>The toast text for a failed request.</summary>
    public static Task<string> MessageAsync(Exception ex, string fallback)
        => IsThrottled(ex) ? Task.FromResult("请求过于频繁，请稍后重试") : ApiErrors.FailureMessageAsync(ex, fallback);
}
