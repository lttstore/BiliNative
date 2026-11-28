namespace BiliNative.Network.Text;

/// <summary>A web address found in text.</summary>
/// <param name="Start">Index of the first character of the address as written.</param>
/// <param name="Length">Length of the address as written.</param>
/// <param name="Url">Absolute http or https address it opens; https is added to an address written without a scheme.</param>
public sealed record TextLink(int Start, int Length, Uri Url);

/// <summary>A run of plain text, or a link with the address it opens.</summary>
/// <param name="Text">The text as written.</param>
/// <param name="Url">For a link, the address it opens; null for plain text.</param>
public sealed record LinkSegment(string Text, Uri? Url)
{
    public bool IsLink => Url is not null;
}

/// <summary>
/// Finds web addresses in user-written plain text such as video descriptions. Recognised forms:
/// <list type="bullet">
/// <item><c>http://</c> and <c>https://</c> addresses (any letter case) with a valid host name, IPv4 address or
/// <c>localhost</c>;</item>
/// <item>addresses without a scheme that start with <c>www.</c> and have a host of at least three labels;</item>
/// <item>addresses without a scheme on <c>b23.tv</c>, <c>bilibili.com</c> or a subdomain of it, followed by a path
/// (<c>b23.tv/…</c>, <c>space.bilibili.com/…</c>).</item>
/// </list>
/// Other bare domains, e-mail addresses and version numbers stay plain text. An address starts after a character
/// that cannot be part of a host or path, and ends at the first space, non-ASCII character (Chinese text, full-width
/// punctuation) or character not allowed in a URL. Trailing sentence punctuation is left out, as are closing
/// brackets without an opening one inside the address. A second <c>http(s)://</c> directly after a comma or
/// semicolon starts a new address.
/// </summary>
public static class TextLinks
{
    private const string Http = "http://";
    private const string Https = "https://";
    private const string Www = "www.";

    /// <summary>Characters that may not come right before an address.</summary>
    private const string JoiningPunctuation = ".-_@/%+=&#~";

    /// <summary>Punctuation dropped from the end of an address: it ends the sentence rather than the address.</summary>
    private const string TrailingPunctuation = ".,;:!?'*";

    /// <summary>Hosts linked without a scheme; their subdomains are linked as well, except for b23.tv.</summary>
    private const string ShortHost = "b23.tv";
    private const string SiteHost = "bilibili.com";

    /// <summary>The addresses in <paramref name="text"/>, in order and not overlapping.</summary>
    public static IReadOnlyList<TextLink> Find(string? text)
    {
        var links = new List<TextLink>();
        if (string.IsNullOrEmpty(text))
        {
            return links;
        }
        var index = 0;
        while (index < text.Length)
        {
            if (CanStartAt(text, index) && TryMatch(text, index) is { } link)
            {
                links.Add(link);
                index = link.Start + link.Length;
            }
            else
            {
                index++;
            }
        }
        return links;
    }

    /// <summary>
    /// Splits <paramref name="text"/> into plain runs and links; joined, the segments give the text back unchanged.
    /// </summary>
    public static IReadOnlyList<LinkSegment> Split(string? text)
    {
        var segments = new List<LinkSegment>();
        if (string.IsNullOrEmpty(text))
        {
            return segments;
        }
        var position = 0;
        foreach (var link in Find(text))
        {
            if (link.Start > position)
            {
                segments.Add(new LinkSegment(text[position..link.Start], null));
            }
            segments.Add(new LinkSegment(text.Substring(link.Start, link.Length), link.Url));
            position = link.Start + link.Length;
        }
        if (position < text.Length)
        {
            segments.Add(new LinkSegment(text[position..], null));
        }
        return segments;
    }

    private static bool CanStartAt(string text, int index)
    {
        if (!char.IsAsciiLetterOrDigit(text[index]))
        {
            return false;
        }
        if (index == 0)
        {
            return true;
        }
        var previous = text[index - 1];
        return !char.IsAsciiLetterOrDigit(previous) && !JoiningPunctuation.Contains(previous);
    }

    private static TextLink? TryMatch(string text, int start)
    {
        var schemeLength = StartsWith(text, start, Https) ? Https.Length
            : StartsWith(text, start, Http) ? Http.Length
            : 0;
        // Without a scheme only a few hosts are links; looking at the host first keeps ordinary words cheap.
        if (schemeLength == 0 && !IsSchemelessStart(text, start))
        {
            return null;
        }
        var end = TrimEnd(text, start, ScanEnd(text, start, start + schemeLength));
        if (end <= start + schemeLength)
        {
            return null;
        }
        var candidate = text[start..end];
        var authority = candidate[schemeLength..];
        var hostEnd = authority.IndexOfAny(['/', '?', '#']);
        if (hostEnd < 0)
        {
            hostEnd = authority.Length;
        }
        var host = authority[..hostEnd];

        string address;
        if (schemeLength > 0)
        {
            var at = host.LastIndexOf('@');
            if (at >= 0)
            {
                host = host[(at + 1)..];
            }
            if (StripPort(host) is not { } name
                || !(IsHostName(name) || IsIPv4(name) || name.Equals("localhost", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }
            address = candidate;
        }
        else
        {
            var followedByPath = hostEnd < authority.Length && authority[hostEnd] == '/';
            if (StripPort(host) is not { } name || !IsHostName(name) || !IsSchemelessHost(name, followedByPath))
            {
                return null;
            }
            address = Https + candidate;
        }

        return Uri.TryCreate(address, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && uri.Host.Length > 0
            ? new TextLink(start, end - start, uri)
            : null;
    }

    /// <summary>End of the run of URL characters from <paramref name="from"/>.</summary>
    private static int ScanEnd(string text, int start, int from)
    {
        var end = from;
        while (end < text.Length && IsUrlChar(text[end]))
        {
            // "…/a,https://…": the comma separates two addresses.
            if (end > start && text[end - 1] is ',' or ';' && (StartsWith(text, end, Https) || StartsWith(text, end, Http)))
            {
                break;
            }
            end++;
        }
        return end;
    }

    /// <summary>Drops trailing sentence punctuation and unbalanced closing brackets.</summary>
    private static int TrimEnd(string text, int start, int end)
    {
        while (end > start)
        {
            var last = text[end - 1];
            if (TrailingPunctuation.Contains(last)
                || (last == ')' && Count(text, start, end, '(') < Count(text, start, end, ')'))
                || (last == ']' && Count(text, start, end, '[') < Count(text, start, end, ']')))
            {
                end--;
                continue;
            }
            break;
        }
        return end;
    }

    private static int Count(string text, int start, int end, char c)
    {
        var count = 0;
        for (var i = start; i < end; i++)
        {
            if (text[i] == c)
            {
                count++;
            }
        }
        return count;
    }

    /// <summary>Printable ASCII allowed in a URL (RFC 3986 reserved and unreserved characters, and <c>%</c>).</summary>
    private static bool IsUrlChar(char c) => c is > ' ' and < '\x7F' and not ('<' or '>' or '"' or '{' or '}' or '|' or '\\' or '^' or '`');

    private static bool StartsWith(string text, int index, string value)
        => text.Length - index >= value.Length
            && string.Compare(text, index, value, 0, value.Length, StringComparison.OrdinalIgnoreCase) == 0;

    /// <summary>Whether the host name starting at <paramref name="start"/> can be linked without a scheme.</summary>
    private static bool IsSchemelessStart(string text, int start)
    {
        var end = start;
        while (end < text.Length && (char.IsAsciiLetterOrDigit(text[end]) || text[end] is '.' or '-'))
        {
            end++;
        }
        var host = text.AsSpan(start, end - start).TrimEnd('.');
        return host.StartsWith(Www, StringComparison.OrdinalIgnoreCase)
            || host.Equals(ShortHost, StringComparison.OrdinalIgnoreCase)
            || host.Equals(SiteHost, StringComparison.OrdinalIgnoreCase)
            || host.EndsWith("." + SiteHost, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSchemelessHost(string host, bool followedByPath)
    {
        if (host.StartsWith(Www, StringComparison.OrdinalIgnoreCase))
        {
            return host.Count(c => c == '.') >= 2;
        }
        return followedByPath
            && (host.Equals(ShortHost, StringComparison.OrdinalIgnoreCase)
                || host.Equals(SiteHost, StringComparison.OrdinalIgnoreCase)
                || host.EndsWith("." + SiteHost, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The host without its <c>:port</c>, or null when the port is not a number.</summary>
    private static string? StripPort(string value)
    {
        var colon = value.IndexOf(':');
        if (colon < 0)
        {
            return value;
        }
        var port = value[(colon + 1)..];
        return port.Length is > 0 and <= 5 && port.All(char.IsAsciiDigit) ? value[..colon] : null;
    }

    /// <summary>Two or more dot-separated labels of letters, digits and inner hyphens; the last is letters only.</summary>
    private static bool IsHostName(string host)
    {
        var labels = host.Split('.');
        if (labels.Length < 2)
        {
            return false;
        }
        foreach (var label in labels)
        {
            if (label.Length is 0 or > 63 || label[0] == '-' || label[^1] == '-' || !label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            {
                return false;
            }
        }
        var top = labels[^1];
        return top.Length >= 2 && top.All(char.IsAsciiLetter);
    }

    private static bool IsIPv4(string host)
    {
        var parts = host.Split('.');
        return parts.Length == 4 && parts.All(p => p.Length is > 0 and <= 3 && p.All(char.IsAsciiDigit) && int.Parse(p) <= 255);
    }
}
