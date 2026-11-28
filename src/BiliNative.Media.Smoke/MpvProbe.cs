using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace BiliNative.Media.Smoke;

/// <summary>What libmpv reports for a file played headless (vo=null, ao=null).</summary>
internal sealed class MpvReport
{
    public bool Loaded { get; set; }

    public double Duration { get; set; }

    public List<string> Tracks { get; } = [];

    public string? Title { get; set; }

    public string? Artist { get; set; }

    public List<(double Target, double After, double Played)> Seeks { get; } = [];

    public List<string> Errors { get; } = [];

    public List<string> Warnings { get; } = [];
}

/// <summary>Loads a file in a headless libmpv instance, reads its properties and checks seeking and decoding.</summary>
internal static unsafe partial class MpvProbe
{
    private const string Lib = "libmpv-2.dll";
    private const int FormatFlag = 3;
    private const int FormatInt64 = 4;
    private const int FormatDouble = 5;
    private const int EventLogMessage = 2;
    private const int EventEndFile = 7;
    private const int EventFileLoaded = 8;
    private const int EventPlaybackRestart = 21;

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvEvent
    {
        public int EventId;
        public int Error;
        public ulong ReplyUserData;
        public nint Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvEventLogMessage
    {
        public nint Prefix;
        public nint Level;
        public nint Text;
        public int LogLevel;
    }

    [LibraryImport(Lib, EntryPoint = "mpv_create")]
    private static partial nint Create();

    [LibraryImport(Lib, EntryPoint = "mpv_initialize")]
    private static partial int Initialize(nint ctx);

    [LibraryImport(Lib, EntryPoint = "mpv_terminate_destroy")]
    private static partial void TerminateDestroy(nint ctx);

    [LibraryImport(Lib, EntryPoint = "mpv_set_option_string", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SetOptionString(nint ctx, string name, string data);

    [LibraryImport(Lib, EntryPoint = "mpv_set_property_string", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SetPropertyString(nint ctx, string name, string data);

    [LibraryImport(Lib, EntryPoint = "mpv_get_property", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int GetProperty(nint ctx, string name, int format, void* data);

    [LibraryImport(Lib, EntryPoint = "mpv_get_property_string", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetPropertyString(nint ctx, string name);

    [LibraryImport(Lib, EntryPoint = "mpv_command")]
    private static partial int Command(nint ctx, nint* args);

    [LibraryImport(Lib, EntryPoint = "mpv_request_log_messages", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int RequestLogMessages(nint ctx, string minLevel);

    [LibraryImport(Lib, EntryPoint = "mpv_wait_event")]
    private static partial MpvEvent* WaitEvent(nint ctx, double timeout);

    [LibraryImport(Lib, EntryPoint = "mpv_free")]
    private static partial void Free(nint data);

    public static MpvReport Run(string path, IReadOnlyList<double> seekPercents)
    {
        var report = new MpvReport();
        var ctx = Create();
        if (ctx == 0)
        {
            throw new InvalidOperationException("mpv_create failed");
        }

        try
        {
            SetOptionString(ctx, "vo", "null");
            SetOptionString(ctx, "ao", "null");
            SetOptionString(ctx, "pause", "yes");
            SetOptionString(ctx, "terminal", "no");
            SetOptionString(ctx, "config", "no");
            SetOptionString(ctx, "hwdec", "no");
            Check(Initialize(ctx), "mpv_initialize");
            RequestLogMessages(ctx, "warn");

            RunCommand(ctx, "loadfile", path);
            if (!WaitFor(ctx, EventFileLoaded, TimeSpan.FromSeconds(20), report))
            {
                return report;
            }

            report.Loaded = true;
            WaitFor(ctx, EventPlaybackRestart, TimeSpan.FromSeconds(20), report);
            report.Duration = GetDouble(ctx, "duration");
            var count = GetInt64(ctx, "track-list/count");
            for (var i = 0; i < count; i++)
            {
                var type = GetString(ctx, $"track-list/{i}/type");
                var codec = GetString(ctx, $"track-list/{i}/codec");
                var albumArt = GetFlag(ctx, $"track-list/{i}/albumart");
                var image = GetFlag(ctx, $"track-list/{i}/image");
                report.Tracks.Add($"{type}:{codec}{(albumArt ? " (albumart)" : string.Empty)}{(image && !albumArt ? " (image)" : string.Empty)}");
            }

            report.Title = GetString(ctx, "metadata/by-key/title");
            report.Artist = GetString(ctx, "metadata/by-key/artist");

            foreach (var percent in seekPercents)
            {
                RunCommand(ctx, "seek", percent.ToString(CultureInfo.InvariantCulture), "absolute-percent+exact");
                if (!WaitFor(ctx, EventPlaybackRestart, TimeSpan.FromSeconds(20), report))
                {
                    report.Errors.Add($"no playback restart after seeking to {percent}%");
                    continue;
                }

                var after = GetDouble(ctx, "time-pos");
                SetPropertyString(ctx, "pause", "no");
                Pump(ctx, TimeSpan.FromSeconds(1.5), report);
                SetPropertyString(ctx, "pause", "yes");
                var played = GetDouble(ctx, "time-pos");
                report.Seeks.Add((report.Duration * percent / 100, after, played));
            }

            Pump(ctx, TimeSpan.FromMilliseconds(200), report);
            return report;
        }
        finally
        {
            TerminateDestroy(ctx);
        }
    }

    private static bool WaitFor(nint ctx, int eventId, TimeSpan timeout, MpvReport report)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < timeout)
        {
            var e = WaitEvent(ctx, 0.25);
            if (Handle(e, report) == eventId)
            {
                return true;
            }

            if (e->EventId == EventEndFile)
            {
                report.Errors.Add("playback ended (end-file) while waiting");
                return false;
            }
        }

        report.Errors.Add($"timed out waiting for mpv event {eventId}");
        return false;
    }

    private static void Pump(nint ctx, TimeSpan duration, MpvReport report)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < duration)
        {
            Handle(WaitEvent(ctx, Math.Max(0.01, (duration - watch.Elapsed).TotalSeconds)), report);
        }
    }

    private static int Handle(MpvEvent* e, MpvReport report)
    {
        if (e->EventId == EventLogMessage)
        {
            var message = (MpvEventLogMessage*)e->Data;
            var level = Marshal.PtrToStringUTF8(message->Level) ?? string.Empty;
            var line = $"[{Marshal.PtrToStringUTF8(message->Prefix)}] {Marshal.PtrToStringUTF8(message->Text)?.TrimEnd()}";
            (level is "error" or "fatal" ? report.Errors : report.Warnings).Add(line);
        }

        return e->EventId;
    }

    private static void RunCommand(nint ctx, params string[] args)
    {
        var pointers = stackalloc nint[args.Length + 1];
        try
        {
            for (var i = 0; i < args.Length; i++)
            {
                pointers[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
            }

            pointers[args.Length] = 0;
            Check(Command(ctx, pointers), args[0]);
        }
        finally
        {
            for (var i = 0; i < args.Length; i++)
            {
                Marshal.FreeCoTaskMem(pointers[i]);
            }
        }
    }

    private static double GetDouble(nint ctx, string name)
    {
        double value = double.NaN;
        GetProperty(ctx, name, FormatDouble, &value);
        return value;
    }

    private static long GetInt64(nint ctx, string name)
    {
        long value = 0;
        GetProperty(ctx, name, FormatInt64, &value);
        return value;
    }

    private static bool GetFlag(nint ctx, string name)
    {
        var value = 0;
        GetProperty(ctx, name, FormatFlag, &value);
        return value != 0;
    }

    private static string? GetString(nint ctx, string name)
    {
        var pointer = GetPropertyString(ctx, name);
        if (pointer == 0)
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUTF8(pointer);
        }
        finally
        {
            Free(pointer);
        }
    }

    private static void Check(int status, string what)
    {
        if (status < 0)
        {
            throw new InvalidOperationException($"{what} failed with mpv error {status}");
        }
    }
}
