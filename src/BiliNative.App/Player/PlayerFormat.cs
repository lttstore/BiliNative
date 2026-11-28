using System.Globalization;

namespace BiliNative.App.Player;

/// <summary>Number and time formatting used across the player window.</summary>
public static class PlayerFormat
{
    /// <summary>Counts as the client shows them: 9999, 1.2万, 3.4亿.</summary>
    public static string Count(long value)
    {
        if (value >= 100_000_000)
        {
            return Trim(value / 100_000_000.0) + "亿";
        }
        if (value >= 10_000)
        {
            return Trim(value / 10_000.0) + "万";
        }
        return value.ToString(CultureInfo.InvariantCulture);

        static string Trim(double v) => (Math.Floor(v * 10) / 10).ToString("0.#", CultureInfo.InvariantCulture);
    }

    /// <summary>mm:ss, or h:mm:ss from one hour on.</summary>
    public static string Time(double seconds)
    {
        var total = (int)Math.Max(0, Math.Floor(seconds));
        var h = total / 3600;
        var m = total / 60 % 60;
        var s = total % 60;
        return h > 0 ? $"{h}:{m:D2}:{s:D2}" : $"{m:D2}:{s:D2}";
    }

    public static string Duration(int seconds) => Time(seconds);

    /// <summary>Parses "mm:ss", "h:mm:ss" or plain seconds; null when the text is not a time.</summary>
    public static double? ParseTime(string text)
    {
        var parts = text.Trim().Replace('：', ':').Split(':');
        if (parts.Length is < 1 or > 3)
        {
            return null;
        }
        double seconds = 0;
        foreach (var part in parts)
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            {
                return null;
            }
            seconds = seconds * 60 + n;
        }
        return seconds;
    }

    public static string PublishTime(DateTimeOffset time)
    {
        var local = time.ToLocalTime();
        return local.Year == DateTimeOffset.Now.Year
            ? local.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)
            : local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>Comment time: 刚刚 / N分钟前 / N小时前 / 昨天 / M-d / yyyy-M-d.</summary>
    public static string RelativeTime(DateTimeOffset time)
    {
        var diff = DateTimeOffset.Now - time;
        if (diff.TotalMinutes < 1)
        {
            return "刚刚";
        }
        if (diff.TotalHours < 1)
        {
            return $"{(int)diff.TotalMinutes}分钟前";
        }
        if (diff.TotalDays < 1)
        {
            return $"{(int)diff.TotalHours}小时前";
        }
        var local = time.ToLocalTime();
        var now = DateTimeOffset.Now;
        if (local.Date == now.Date.AddDays(-1))
        {
            return "昨天";
        }
        return local.Year == now.Year
            ? local.ToString("M-d", CultureInfo.InvariantCulture)
            : local.ToString("yyyy-M-d", CultureInfo.InvariantCulture);
    }

    public static string Speed(double speed) => speed.ToString("0.0#", CultureInfo.InvariantCulture) + "x";
}
