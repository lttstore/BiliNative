namespace BiliNative.Network.Session;

/// <summary>One login cookie with its expiry. The value is a credential.</summary>
public sealed record AuthCookie(string Name, string Value, DateTime? ExpiresUtc);
