using System.Runtime.InteropServices;

namespace BiliNative.Player.Interop;

internal enum MpvFormat
{
    None = 0,
    String = 1,
    OsdString = 2,
    Flag = 3,
    Int64 = 4,
    Double = 5,
    Node = 6,
}

internal enum MpvEventId
{
    None = 0,
    Shutdown = 1,
    LogMessage = 2,
    GetPropertyReply = 3,
    SetPropertyReply = 4,
    CommandReply = 5,
    StartFile = 6,
    EndFile = 7,
    FileLoaded = 8,
    ClientMessage = 16,
    VideoReconfig = 17,
    AudioReconfig = 18,
    Seek = 20,
    PlaybackRestart = 21,
    PropertyChange = 22,
    QueueOverflow = 24,
    Hook = 25,
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvEvent
{
    public MpvEventId EventId;
    public int Error;
    public ulong ReplyUserData;
    public nint Data;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvEventProperty
{
    public nint Name;
    public MpvFormat Format;
    public nint Data;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvEventEndFile
{
    public int Reason;
    public int Error;
    public long PlaylistEntryId;
    public long PlaylistInsertId;
    public int PlaylistInsertNumEntries;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvEventLogMessage
{
    public nint Prefix;
    public nint Level;
    public nint Text;
    public int LogLevel;
}

/// <summary><c>mpv_render_param_type</c> values used by the software renderer (render.h).</summary>
internal enum MpvRenderParamType
{
    Invalid = 0,
    ApiType = 1,
    SwSize = 17,
    SwFormat = 18,
    SwStride = 19,
    SwPointer = 20,
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct MpvRenderParam
{
    public MpvRenderParamType Type;
    public void* Data;
}

/// <summary>Bits returned by <c>mpv_render_context_update</c>.</summary>
[Flags]
internal enum MpvRenderUpdateFlags : ulong
{
    None = 0,
    Frame = 1,
}

/// <summary>libmpv client API (client.h, API 2.x).</summary>
internal static unsafe partial class MpvNative
{
    private const string Lib = "libmpv-2.dll";

    [LibraryImport(Lib, EntryPoint = "mpv_create")]
    public static partial nint Create();

    [LibraryImport(Lib, EntryPoint = "mpv_initialize")]
    public static partial int Initialize(nint ctx);

    [LibraryImport(Lib, EntryPoint = "mpv_terminate_destroy")]
    public static partial void TerminateDestroy(nint ctx);

    [LibraryImport(Lib, EntryPoint = "mpv_set_option_string", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int SetOptionString(nint ctx, string name, string data);

    [LibraryImport(Lib, EntryPoint = "mpv_set_property_string", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int SetPropertyString(nint ctx, string name, string data);

    [LibraryImport(Lib, EntryPoint = "mpv_set_property", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int SetProperty(nint ctx, string name, MpvFormat format, void* data);

    [LibraryImport(Lib, EntryPoint = "mpv_get_property", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int GetProperty(nint ctx, string name, MpvFormat format, void* data);

    [LibraryImport(Lib, EntryPoint = "mpv_command")]
    public static partial int Command(nint ctx, nint* args);

    [LibraryImport(Lib, EntryPoint = "mpv_command_async")]
    public static partial int CommandAsync(nint ctx, ulong replyUserData, nint* args);

    [LibraryImport(Lib, EntryPoint = "mpv_observe_property", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int ObserveProperty(nint ctx, ulong replyUserData, string name, MpvFormat format);

    [LibraryImport(Lib, EntryPoint = "mpv_request_log_messages", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int RequestLogMessages(nint ctx, string minLevel);

    [LibraryImport(Lib, EntryPoint = "mpv_wait_event")]
    public static partial MpvEvent* WaitEvent(nint ctx, double timeout);

    [LibraryImport(Lib, EntryPoint = "mpv_wakeup")]
    public static partial void Wakeup(nint ctx);

    [LibraryImport(Lib, EntryPoint = "mpv_free")]
    public static partial void Free(nint data);

    [LibraryImport(Lib, EntryPoint = "mpv_error_string")]
    public static partial nint ErrorString(int error);

    [LibraryImport(Lib, EntryPoint = "mpv_render_context_create")]
    public static partial int RenderContextCreate(nint* result, nint ctx, MpvRenderParam* parameters);

    [LibraryImport(Lib, EntryPoint = "mpv_render_context_set_update_callback")]
    public static partial void RenderContextSetUpdateCallback(nint renderCtx, delegate* unmanaged[Cdecl]<nint, void> callback, nint callbackCtx);

    [LibraryImport(Lib, EntryPoint = "mpv_render_context_update")]
    public static partial ulong RenderContextUpdate(nint renderCtx);

    [LibraryImport(Lib, EntryPoint = "mpv_render_context_render")]
    public static partial int RenderContextRender(nint renderCtx, MpvRenderParam* parameters);

    [LibraryImport(Lib, EntryPoint = "mpv_render_context_free")]
    public static partial void RenderContextFree(nint renderCtx);

    public static string DescribeError(int error) => Marshal.PtrToStringUTF8(ErrorString(error)) ?? error.ToString();

    /// <summary>Runs a command given as separate arguments (no quoting/escaping needed).</summary>
    public static int Command(nint ctx, ReadOnlySpan<string> args, bool async = false, ulong userData = 0)
    {
        var count = args.Length;
        var ptrs = stackalloc nint[count + 1];
        try
        {
            for (var i = 0; i < count; i++)
            {
                ptrs[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
            }
            ptrs[count] = 0;
            return async ? CommandAsync(ctx, userData, ptrs) : Command(ctx, ptrs);
        }
        finally
        {
            for (var i = 0; i < count; i++)
            {
                if (ptrs[i] != 0)
                {
                    Marshal.FreeCoTaskMem(ptrs[i]);
                }
            }
        }
    }
}
