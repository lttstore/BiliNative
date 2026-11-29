using System.Runtime.InteropServices;

namespace BiliNative.App.Player.Tuning;

/// <summary>The graphics adapters of the computer, as DXGI lists them.</summary>
internal static unsafe partial class GraphicsAdapters
{
    private const uint NvidiaVendorId = 0x10DE;
    private const uint SoftwareAdapter = 2;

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
