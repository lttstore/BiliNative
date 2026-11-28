using BiliNative.Network;

namespace BiliNative.App.Services;

internal static class ApiErrors
{
    /// <summary>The message for a failed request; an expired login is refreshed first.</summary>
    public static async Task<string> FailureMessageAsync(Exception ex, string fallback)
    {
        if (ex is BiliApiException { Code: BiliErrorCodes.NotLoggedIn })
        {
            await AccountService.RefreshAsync();
            return "登录已失效，请重新登录";
        }
        return ex is BiliApiException { BiliMessage.Length: > 0 } api ? api.BiliMessage : fallback;
    }
}
