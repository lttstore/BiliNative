using System.Security.Cryptography;
using System.Text;

namespace BiliNative.Network.Signing;

/// <summary>HMAC-SHA256 signature for <c>GenWebTicket</c>: <c>hexsign = hmac_sha256("XgwSnGZ1p", "ts" + unixSeconds)</c>.</summary>
internal static class WebTicketSigner
{
    public const string KeyId = "ec02";

    private static readonly byte[] Secret = "XgwSnGZ1p"u8.ToArray();

    public static string Sign(long unixSeconds)
    {
        var message = Encoding.UTF8.GetBytes("ts" + unixSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return Convert.ToHexStringLower(HMACSHA256.HashData(Secret, message));
    }
}
