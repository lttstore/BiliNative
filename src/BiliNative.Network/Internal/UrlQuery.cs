namespace BiliNative.Network.Internal;

internal static class UrlQuery
{
    /// <summary>Returns the raw (still encoded) value of a query parameter, or null.</summary>
    public static string? GetValue(Uri url, string name)
    {
        var query = url.Query.AsSpan();
        if (query.StartsWith("?"))
        {
            query = query[1..];
        }

        foreach (var range in query.Split('&'))
        {
            var pair = query[range];
            var eq = pair.IndexOf('=');
            var key = eq >= 0 ? pair[..eq] : pair;
            if (key.SequenceEqual(name))
            {
                return eq >= 0 ? pair[(eq + 1)..].ToString() : string.Empty;
            }
        }

        return null;
    }
}
