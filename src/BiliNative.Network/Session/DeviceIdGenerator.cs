using System.Globalization;
using System.Security.Cryptography;

namespace BiliNative.Network.Session;

/// <summary>Client-side generators matching the web client's cookie formats.</summary>
internal static class DeviceIdGenerator
{
    private const string UpperHex = "0123456789ABCDEF";

    /// <summary><c>_uuid</c>: <c>XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX{ms % 100000:D5}infoc</c>.</summary>
    public static string CreateUuid(DateTimeOffset now)
    {
        var tail = (now.ToUnixTimeMilliseconds() % 100_000).ToString("D5", CultureInfo.InvariantCulture);
        return $"{Hex(8)}-{Hex(4)}-{Hex(4)}-{Hex(4)}-{Hex(12)}{tail}infoc";
    }

    /// <summary><c>b_lsid</c>: 8 random hex digits, underscore, current unix milliseconds in uppercase hex. Per browsing session.</summary>
    public static string CreateLsid(DateTimeOffset now) =>
        $"{Hex(8)}_{now.ToUnixTimeMilliseconds().ToString("X", CultureInfo.InvariantCulture)}";

    /// <summary><c>buvid_fp</c>: 32 lowercase hex digits (the browser derives it from a fingerprint hash).</summary>
    public static string CreateFingerprint() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    /// <summary><c>session</c> parameter of playurl: <c>md5(buvid3 + unix milliseconds)</c>.</summary>
    public static string CreatePlaySession(string buvid3, DateTimeOffset now)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(buvid3 + now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
        return Convert.ToHexStringLower(MD5.HashData(bytes));
    }

    private static string Hex(int length) => RandomNumberGenerator.GetString(UpperHex, length);
}
