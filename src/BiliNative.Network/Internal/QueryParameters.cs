using System.Globalization;
using System.Text;

namespace BiliNative.Network.Internal;

/// <summary>Ordered query parameter list with encodeURIComponent-compatible encoding (uppercase hex, space as %20).</summary>
internal sealed class QueryParameters
{
    private readonly List<KeyValuePair<string, string>> _items = [];

    public IReadOnlyList<KeyValuePair<string, string>> Items => _items;

    public QueryParameters Add(string key, string? value)
    {
        _items.Add(new(key, value ?? string.Empty));
        return this;
    }

    public QueryParameters Add(string key, long value) => Add(key, value.ToString(CultureInfo.InvariantCulture));

    public QueryParameters Add(string key, bool value) => Add(key, value ? "true" : "false");

    public QueryParameters Clone()
    {
        var copy = new QueryParameters();
        copy._items.AddRange(_items);
        return copy;
    }

    public static string Encode(IEnumerable<KeyValuePair<string, string>> items)
    {
        var builder = new StringBuilder();
        foreach (var (key, value) in items)
        {
            if (builder.Length > 0)
            {
                builder.Append('&');
            }

            builder.Append(Uri.EscapeDataString(key)).Append('=').Append(Uri.EscapeDataString(value));
        }

        return builder.ToString();
    }

    public override string ToString() => Encode(_items);
}
