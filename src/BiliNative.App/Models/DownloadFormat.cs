namespace BiliNative.App.Models;

/// <summary>Text formats used by the download UI.</summary>
public static class DownloadFormat
{
    public static string Size(long bytes)
    {
        const double kb = 1024;
        const double mb = kb * 1024;
        const double gb = mb * 1024;
        return bytes switch
        {
            >= (long)gb => $"{bytes / gb:0.##}GB",
            >= (long)mb => $"{bytes / mb:0.##}MB",
            >= (long)kb => $"{bytes / kb:0.##}KB",
            _ => $"{bytes}B",
        };
    }

    public static string Duration(int seconds)
    {
        var span = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return span.TotalHours >= 1
            ? $"{(int)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}"
            : $"{span.Minutes:00}:{span.Seconds:00}";
    }
}
