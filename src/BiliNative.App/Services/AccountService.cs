using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using BiliNative.App.Controls;
using BiliNative.Network;
using BiliNative.Network.Models;
using BiliNative.Network.Session;
using Microsoft.UI.Xaml;

namespace BiliNative.App.Services;

/// <summary>
/// The logged-in account of the app: restores the login at startup, keeps it between launches and publishes the
/// profile. All members are used from the UI thread.
/// </summary>
/// <remarks>
/// The login cookies are stored in %LOCALAPPDATA%\BiliNative\session.bin, encrypted with DPAPI for the current
/// Windows user, so the file is useless on another account or machine.
/// </remarks>
internal static partial class AccountService
{
    private static readonly string StorePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BiliNative", "session.bin");

    private static Task<bool>? s_loginPrompt;

    /// <summary>
    /// The account, or null while logged out. While <see cref="IsProfilePending"/> it is a stand-in that only knows
    /// the account id.
    /// </summary>
    public static AccountProfile? Profile { get; private set; }

    public static AccountStat? Stat { get; private set; }

    public static bool IsLoggedIn => Profile is not null;

    /// <summary>True while the session is logged in but its profile could not be loaded yet.</summary>
    public static bool IsProfilePending { get; private set; }

    /// <summary>True when the profile or the counters are missing and another <see cref="RefreshAsync"/> is due.</summary>
    public static bool NeedsRefresh => IsLoggedIn && (IsProfilePending || Stat is null);

    /// <summary>Raised when <see cref="Profile"/> or <see cref="Stat"/> changed.</summary>
    public static event Action? Changed;

    /// <summary>Restores the saved login, if any, and loads its profile.</summary>
    public static async Task InitializeAsync()
    {
        if (LoadCookies() is { Count: > 0 } cookies)
        {
            App.Bili.Session.ImportAuthCookies(cookies);
            await RefreshAsync();
        }
    }

    /// <summary>
    /// Reloads the profile and the counters; returns null on success and the reason otherwise. A login the server no
    /// longer accepts is dropped. A failed request keeps the login: what is known stays, and a session without a
    /// loaded profile is published as a stand-in profile until a later refresh succeeds.
    /// </summary>
    public static async Task<string?> RefreshAsync()
    {
        var session = App.Bili.Session;
        try
        {
            var profile = await App.Bili.Account.GetProfileAsync();
            if (profile is null)
            {
                if (session.IsAuthenticated)
                {
                    AppLog.Write("account", "saved login is no longer valid");
                    session.ClearAuthCookies();
                }
                DeleteStore();
                IsProfilePending = false;
                Publish(null, null);
                return null;
            }

            SaveCookies(session.ExportAuthCookies());
            IsProfilePending = false;
            Publish(profile, Stat);
            Publish(profile, await App.Bili.Account.GetStatAsync());
            return null;
        }
        catch (Exception ex) when (ex is BiliApiException or HttpRequestException or TaskCanceledException)
        {
            AppLog.Write("account", $"profile refresh failed: {ex.Message}");
            if (session.IsAuthenticated && (Profile is null || IsProfilePending))
            {
                // The login itself is valid: keep it for the next launch and show the account as logged in.
                SaveCookies(session.ExportAuthCookies());
                IsProfilePending = true;
                Publish(PendingProfile(session), null);
            }
            return FailureReason(ex);
        }
    }

    /// <summary>
    /// Logs out; returns null on success and the reason otherwise. After a failed request the account stays logged
    /// in, unless the server reports that the login had already ended.
    /// </summary>
    public static async Task<string?> LogoutAsync()
    {
        try
        {
            await App.Bili.Account.LogoutAsync();
        }
        catch (Exception ex) when (ex is BiliApiException or HttpRequestException or TaskCanceledException)
        {
            AppLog.Write("account", $"logout failed: {ex.Message}");
            if (ex is BiliApiException)
            {
                // The server answered: check whether the login is still valid at all.
                await RefreshAsync();
                if (!IsLoggedIn)
                {
                    return null;
                }
            }
            return FailureReason(ex);
        }
        DeleteStore();
        IsProfilePending = false;
        Publish(null, null);
        return null;
    }

    private static string FailureReason(Exception ex) => ex switch
    {
        BiliApiException { BiliMessage.Length: > 0 } api => api.BiliMessage,
        BiliApiException api => $"服务器返回错误（{api.Code}）",
        TaskCanceledException => "网络请求超时",
        _ => "网络连接失败",
    };

    // DedeUserID is the account id; it is the only profile field known without the profile request.
    private static AccountProfile PendingProfile(BiliSession session)
    {
        _ = long.TryParse(session.GetCookie("DedeUserID"), NumberStyles.None, CultureInfo.InvariantCulture, out var mid);
        return new AccountProfile(mid, mid > 0 ? $"用户{mid}" : "已登录用户", null, 0, false, null, 0, 0);
    }

    /// <summary>
    /// True when an account is logged in; otherwise opens the login dialog and reports whether the login succeeded.
    /// </summary>
    public static Task<bool> RequireLoginAsync(FrameworkElement anchor)
    {
        if (IsLoggedIn)
        {
            return Task.FromResult(true);
        }
        if (s_loginPrompt is { IsCompleted: false } open)
        {
            return open;
        }
        return s_loginPrompt = PromptAsync(anchor);
    }

    private static async Task<bool> PromptAsync(FrameworkElement anchor)
    {
        if (!await new LoginDialog().ShowAsync(anchor))
        {
            return false;
        }
        if (await RefreshAsync() is { } reason && IsLoggedIn)
        {
            BiliToast.Show(anchor, $"已登录，账号信息加载失败：{reason}");
        }
        return IsLoggedIn;
    }

    private static void Publish(AccountProfile? profile, AccountStat? stat)
    {
        if (Equals(Profile, profile) && Equals(Stat, stat))
        {
            return;
        }
        Profile = profile;
        Stat = stat;
        Changed?.Invoke();
    }

    #region Store

    // One cookie per line: name, value, expiry ticks (0 = session cookie), tab separated.
    private static void SaveCookies(IReadOnlyList<AuthCookie> cookies)
    {
        var text = new StringBuilder();
        foreach (var cookie in cookies)
        {
            text.Append(cookie.Name).Append('\t').Append(cookie.Value).Append('\t')
                .Append((cookie.ExpiresUtc?.Ticks ?? 0).ToString(CultureInfo.InvariantCulture)).Append('\n');
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            File.WriteAllBytes(StorePath, Protect(Encoding.UTF8.GetBytes(text.ToString()), encrypt: true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Write("account", $"saving the login failed: {ex.Message}");
        }
    }

    private static List<AuthCookie>? LoadCookies()
    {
        try
        {
            if (!File.Exists(StorePath))
            {
                return null;
            }
            var text = Encoding.UTF8.GetString(Protect(File.ReadAllBytes(StorePath), encrypt: false));
            var cookies = new List<AuthCookie>();
            foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split('\t');
                if (parts.Length == 3 && long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks))
                {
                    cookies.Add(new AuthCookie(parts[0], parts[1], ticks == 0 ? null : new DateTime(ticks, DateTimeKind.Utc)));
                }
            }
            return cookies;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Write("account", $"reading the saved login failed: {ex.Message}");
            return null;
        }
    }

    private static void DeleteStore()
    {
        try
        {
            File.Delete(StorePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static unsafe byte[] Protect(byte[] data, bool encrypt)
    {
        fixed (byte* input = data)
        {
            var source = new DataBlob { Size = (uint)data.Length, Data = input };
            DataBlob result;
            var ok = encrypt
                ? CryptProtectData(&source, null, null, null, null, 0, &result)
                : CryptUnprotectData(&source, null, null, null, null, 0, &result);
            if (!ok)
            {
                throw new InvalidOperationException($"DPAPI failed: {Marshal.GetLastPInvokeError()}");
            }
            try
            {
                return new ReadOnlySpan<byte>(result.Data, (int)result.Size).ToArray();
            }
            finally
            {
                LocalFree((nint)result.Data);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct DataBlob
    {
        public uint Size;
        public byte* Data;
    }

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool CryptProtectData(
        DataBlob* dataIn, char* description, DataBlob* entropy, void* reserved, void* prompt, uint flags, DataBlob* dataOut);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool CryptUnprotectData(
        DataBlob* dataIn, char** description, DataBlob* entropy, void* reserved, void* prompt, uint flags, DataBlob* dataOut);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint handle);

    #endregion
}
