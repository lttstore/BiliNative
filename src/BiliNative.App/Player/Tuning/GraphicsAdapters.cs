using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace BiliNative.App.Player.Tuning;

/// <summary>The graphics adapters of the computer, as DXGI lists them.</summary>
internal static unsafe partial class GraphicsAdapters
{
    private const uint NvidiaVendorId = 0x10DE;
    private const uint SoftwareAdapter = 2;

    /// <summary>The device settings of the display adapters, one numbered key each.</summary>
    private const string DisplayAdapterClass = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    // Positions in the interfaces' method tables.
    private const int Release = 2;
    private const int GetDesc1 = 10;
    private const int EnumAdapters1 = 12;

    private static readonly Lazy<string?> RtxAdapter = new(FindRtx);

    /// <summary>
    /// The description of the first NVIDIA RTX adapter, by which mpv's <c>d3d11-adapter</c> selects it; null on a
    /// computer without one. Read once: an adapter attached later is found when the app is started again.
    /// </summary>
    public static string? Rtx => RtxAdapter.Value;

    /// <summary>
    /// Whether RTX Video Super Resolution is turned on in the driver's settings (NVIDIA App, System &gt; Video, or the
    /// NVIDIA Control Panel's video image settings) for the <see cref="Rtx"/> adapter: without it the driver takes
    /// the request to enlarge with it and scales the way any adapter does. False on a computer without the adapter;
    /// true when the settings cannot be read, so that what cannot be told is not held against the user.
    /// <para>
    /// The driver keeps the setting with the adapter's device settings, as 0 for off and 1 to 5 for a quality level
    /// or Auto, and has it off until the user turns it on.
    /// </para>
    /// </summary>
    public static bool IsVideoSuperResolutionOn()
    {
        if (Rtx is not { } name)
        {
            return false;
        }
        try
        {
            using var adapters = Registry.LocalMachine.OpenSubKey(DisplayAdapterClass);
            if (adapters is null)
            {
                return true;
            }
            var found = false;
            foreach (var number in adapters.GetSubKeyNames())
            {
                if (number.Length != 4 || !number.All(char.IsAsciiDigit))
                {
                    continue;
                }
                using var adapter = adapters.OpenSubKey(number);
                if (adapter?.GetValue("DriverDesc") as string != name)
                {
                    continue;
                }
                found = true;
                if (adapter.GetValue("_User_Global_VAL_SuperResolution") is int level && level != 0)
                {
                    return true;
                }
            }
            return !found;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return true;
        }
    }

    private static string? FindRtx()
    {
        var factoryId = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        void*** factory;
        if (CreateDXGIFactory1(&factoryId, &factory) < 0)
        {
            return null;
        }
        try
        {
            for (uint index = 0; ; index++)
            {
                void*** adapter;
                if (((delegate* unmanaged[Stdcall]<void*, uint, void****, int>)(*factory)[EnumAdapters1])(factory, index, &adapter) < 0)
                {
                    return null;
                }
                try
                {
                    AdapterDescription description;
                    if (((delegate* unmanaged[Stdcall]<void*, AdapterDescription*, int>)(*adapter)[GetDesc1])(adapter, &description) < 0)
                    {
                        continue;
                    }
                    var name = new string(description.Description);
                    if (description.VendorId == NvidiaVendorId && (description.Flags & SoftwareAdapter) == 0
                        && name.Contains("RTX", StringComparison.OrdinalIgnoreCase))
                    {
                        return name;
                    }
                }
                finally
                {
                    ((delegate* unmanaged[Stdcall]<void*, uint>)(*adapter)[Release])(adapter);
                }
            }
        }
        finally
        {
            ((delegate* unmanaged[Stdcall]<void*, uint>)(*factory)[Release])(factory);
        }
    }

    /// <summary>DXGI_ADAPTER_DESC1.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterDescription
    {
        public fixed char Description[128];
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public nuint DedicatedVideoMemory;
        public nuint DedicatedSystemMemory;
        public nuint SharedSystemMemory;
        public long AdapterLuid;
        public uint Flags;
    }

    [LibraryImport("dxgi.dll")]
    private static partial int CreateDXGIFactory1(Guid* interfaceId, void**** factory);
}
