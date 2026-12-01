using System.Runtime.InteropServices;
using System.Text;
using BiliNative.App.Services;

namespace BiliNative.App.Player.Tuning;

/// <summary>
/// Finds the graphics adapter frame interpolation runs on: mpv's <c>fruc_vulkan</c> filter takes the motion between
/// two frames from the optical flow engine of an NVIDIA adapter, through the Vulkan extension
/// <c>VK_NV_optical_flow</c>, and needs flow in both directions on a grid of 4×4 pixels.
/// <para>
/// Asks the Vulkan loader directly: listing the adapters loads the drivers and may wake a sleeping discrete
/// adapter for a moment, so it is done only when frame interpolation is asked about.
/// </para>
/// </summary>
internal static unsafe partial class OpticalFlowAdapter
{
    private const uint NvidiaVendorId = 0x10DE;
    private const string Extension = "VK_NV_optical_flow";
    private const uint ApiVersion11 = (1u << 22) | (1u << 12);

    private const int StructureTypeApplicationInfo = 0;
    private const int StructureTypeInstanceCreateInfo = 1;
    private const int StructureTypeFeatures2 = 1000059000;
    private const int StructureTypeProperties2 = 1000059001;
    private const int StructureTypeOpticalFlowFeatures = 1000464000;
    private const int StructureTypeOpticalFlowProperties = 1000464001;
    private const uint OutputGrid4x4 = 0x4;

    /// <summary>VkPhysicalDeviceProperties2: the device name follows sType, pNext and four 32-bit fields.</summary>
    private const int DeviceNameOffset = 16 + 5 * sizeof(uint);
    private const int VendorIdOffset = 16 + 2 * sizeof(uint);
    private const int DeviceNameLength = 256;

    /// <summary>
    /// The name by which mpv's <c>vulkan-device</c> selects the adapter, or null when this computer has none that
    /// supports frame interpolation, its driver has no Vulkan, or the loader is missing.
    /// </summary>
    public static string? Find()
    {
        try
        {
            return FindCore();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            AppLog.Write("playback", $"frame interpolation: no Vulkan loader ({ex.Message})");
            return null;
        }
    }

    private static string? FindCore()
    {
        var appName = Marshal.StringToCoTaskMemUTF8("BiliNative");
        try
        {
            var app = new ApplicationInfo
            {
                SType = StructureTypeApplicationInfo,
                ApplicationName = appName,
                ApiVersion = ApiVersion11,
            };
            var create = new InstanceCreateInfo { SType = StructureTypeInstanceCreateInfo, ApplicationInfo = &app };
            var result = vkCreateInstance(&create, 0, out var instance);
            if (result != 0)
            {
                AppLog.Write("playback", $"frame interpolation: no Vulkan instance ({result})");
                return null;
            }
            try
            {
                uint count = 0;
                vkEnumeratePhysicalDevices(instance, &count, null);
                var devices = new nint[count];
                fixed (nint* list = devices)
                {
                    vkEnumeratePhysicalDevices(instance, &count, list);
                }
                foreach (var device in devices.AsSpan(0, (int)count))
                {
                    if (Describe(device) is { } name)
                    {
                        AppLog.Write("playback", $"frame interpolation: {name} supports it");
                        return name;
                    }
                }
                AppLog.Write("playback", $"frame interpolation: none of {count} Vulkan adapters supports it");
                return null;
            }
            finally
            {
                vkDestroyInstance(instance, 0);
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(appName);
        }
    }

    /// <summary>The name of <paramref name="device"/> when it supports frame interpolation, otherwise null.</summary>
    private static string? Describe(nint device)
    {
        var flow = new OpticalFlowProperties { SType = StructureTypeOpticalFlowProperties };
        var properties = stackalloc byte[4096];
        new Span<byte>(properties, 4096).Clear();
        *(int*)properties = StructureTypeProperties2;
        *(void**)(properties + 8) = &flow;
        vkGetPhysicalDeviceProperties2(device, properties);
        var nameBytes = new ReadOnlySpan<byte>(properties + DeviceNameOffset, DeviceNameLength);
        var nameEnd = nameBytes.IndexOf((byte)0);
        var name = Encoding.UTF8.GetString(nameEnd < 0 ? nameBytes : nameBytes[..nameEnd]);
        if (*(uint*)(properties + VendorIdOffset) != NvidiaVendorId || !HasExtension(device))
        {
            return null;
        }

        var flowFeatures = new OpticalFlowFeatures { SType = StructureTypeOpticalFlowFeatures };
        var features = stackalloc byte[1024];
        new Span<byte>(features, 1024).Clear();
        *(int*)features = StructureTypeFeatures2;
        *(void**)(features + 8) = &flowFeatures;
        vkGetPhysicalDeviceFeatures2(device, features);
        if (flowFeatures.OpticalFlow == 0 || flow.BidirectionalFlowSupported == 0 || (flow.SupportedOutputGridSizes & OutputGrid4x4) == 0)
        {
            AppLog.Write("playback", FormattableString.Invariant(
                $"frame interpolation: {name} has optical flow without what it needs (feature {flowFeatures.OpticalFlow}, both ways {flow.BidirectionalFlowSupported}, grids 0x{flow.SupportedOutputGridSizes:x})"));
            return null;
        }
        return name.Length > 0 ? name : null;
    }

    private static bool HasExtension(nint device)
    {
        uint count = 0;
        vkEnumerateDeviceExtensionProperties(device, 0, &count, null);
        var extensions = new ExtensionProperties[count];
        fixed (ExtensionProperties* list = extensions)
        {
            vkEnumerateDeviceExtensionProperties(device, 0, &count, list);
        }
        var wanted = Encoding.ASCII.GetBytes(Extension);
        foreach (ref var extension in extensions.AsSpan(0, (int)count))
        {
            fixed (byte* name = extension.ExtensionName)
            {
                var span = new ReadOnlySpan<byte>(name, 256);
                var end = span.IndexOf((byte)0);
                if (span[..(end < 0 ? 256 : end)].SequenceEqual(wanted))
                {
                    return true;
                }
            }
        }
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ApplicationInfo
    {
        public int SType;
        public nint Next;
        public nint ApplicationName;
        public uint ApplicationVersion;
        public nint EngineName;
        public uint EngineVersion;
        public uint ApiVersion;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InstanceCreateInfo
    {
        public int SType;
        public nint Next;
        public uint Flags;
        public ApplicationInfo* ApplicationInfo;
        public uint EnabledLayerCount;
        public nint EnabledLayerNames;
        public uint EnabledExtensionCount;
        public nint EnabledExtensionNames;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtensionProperties
    {
        public fixed byte ExtensionName[256];
        public uint SpecVersion;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OpticalFlowFeatures
    {
        public int SType;
        public nint Next;
        public uint OpticalFlow;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OpticalFlowProperties
    {
        public int SType;
        public nint Next;
        public uint SupportedOutputGridSizes;
        public uint SupportedHintGridSizes;
        public uint HintSupported;
        public uint CostSupported;
        public uint BidirectionalFlowSupported;
        public uint GlobalFlowSupported;
        public uint MinWidth;
        public uint MinHeight;
        public uint MaxWidth;
        public uint MaxHeight;
        public uint MaxNumRegionsOfInterest;
    }

    [LibraryImport("vulkan-1.dll")]
    private static partial int vkCreateInstance(InstanceCreateInfo* createInfo, nint allocator, out nint instance);

    [LibraryImport("vulkan-1.dll")]
    private static partial void vkDestroyInstance(nint instance, nint allocator);

    [LibraryImport("vulkan-1.dll")]
    private static partial int vkEnumeratePhysicalDevices(nint instance, uint* count, nint* devices);

    [LibraryImport("vulkan-1.dll")]
    private static partial int vkEnumerateDeviceExtensionProperties(nint device, nint layerName, uint* count, ExtensionProperties* properties);

    [LibraryImport("vulkan-1.dll")]
    private static partial void vkGetPhysicalDeviceProperties2(nint device, void* properties);

    [LibraryImport("vulkan-1.dll")]
    private static partial void vkGetPhysicalDeviceFeatures2(nint device, void* features);
}
