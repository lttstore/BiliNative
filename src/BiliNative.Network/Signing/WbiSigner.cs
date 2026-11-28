using System.Security.Cryptography;
using System.Text;
using BiliNative.Network.Internal;

namespace BiliNative.Network.Signing;

/// <summary>
/// WBI request signing used by the web client: <c>w_rid = md5(sorted_query + mixin_key)</c>, with <c>wts</c> in unix seconds.
/// </summary>
public static class WbiSigner
{
    private static readonly byte[] MixinKeyEncTab =
    [
        46, 47, 18, 2, 53, 8, 23, 32, 15, 50, 10, 31, 58, 3, 45, 35, 27, 43, 5, 49,
        33, 9, 42, 19, 29, 28, 14, 39, 12, 38, 41, 13, 37, 48, 7, 16, 24, 55, 40,
        61, 26, 17, 0, 1, 60, 51, 30, 4, 22, 25, 54, 21, 56, 59, 6, 63, 57, 62, 11,
        36, 20, 34, 44, 52,
    ];

    /// <summary>Extracts the key from a disguised key URL such as <c>https://i0.hdslb.com/bfs/wbi/{key}.png</c>.</summary>
    public static string? ExtractKeyFromUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        var slash = url.LastIndexOf('/');
        var name = slash >= 0 ? url[(slash + 1)..] : url;
        var dot = name.IndexOf('.');
        if (dot >= 0)
        {
            name = name[..dot];
        }

        return name.Length == 32 ? name : null;
    }

    /// <summary>Builds the 32-character mixin key from img_key + sub_key.</summary>
    public static string GetMixinKey(string imgKey, string subKey)
    {
        var raw = imgKey + subKey;
        if (raw.Length < 64)
        {
            throw new ArgumentException("img_key and sub_key must be 32 characters each.");
        }

        Span<char> mixed = stackalloc char[32];
        for (var i = 0; i < 32; i++)
        {
            mixed[i] = raw[MixinKeyEncTab[i]];
        }

        return new string(mixed);
    }

    /// <summary>
    /// Returns the signed query string: parameters plus <c>wts</c>, sorted by key, with <c>!'()*</c> removed from
    /// values, followed by <c>w_rid</c>.
    /// </summary>
    internal static string Sign(QueryParameters parameters, string mixinKey, long unixSeconds)
    {
        var items = new List<KeyValuePair<string, string>>(parameters.Items.Count + 1);
        foreach (var (key, value) in parameters.Items)
        {
            items.Add(new(key, StripReservedCharacters(value)));
        }

        items.Add(new("wts", unixSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        items.Sort(static (a, b) => string.CompareOrdinal(a.Key, b.Key));

        var query = QueryParameters.Encode(items);
        var hash = MD5.HashData(Encoding.UTF8.GetBytes(query + mixinKey));
        return query + "&w_rid=" + Convert.ToHexStringLower(hash);
    }

    private static string StripReservedCharacters(string value)
    {
        if (value.AsSpan().IndexOfAny("!'()*") < 0)
        {
            return value;
        }

        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (ch is not ('!' or '\'' or '(' or ')' or '*'))
            {
                builder.Append(ch);
            }
        }

        return builder.ToString();
    }
}
