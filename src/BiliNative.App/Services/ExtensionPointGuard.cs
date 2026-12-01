using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace BiliNative.App.Services;

/// <summary>
/// Keeps third-party DLLs that inject through global window hooks or AppInit out of the process.
/// Frame-rate overlays (RivaTuner Statistics Server, shipped with MSI Afterburner) inject this way and hook the
/// swap chain's Present. On laptops with a sleeping discrete GPU the hook's periodic GPU queries block Present for
/// 100–400 ms every few seconds, which shows as stutter in the video.
/// <para>
/// The same overlays, and those of Steam, Epic and OBS, also register implicit Vulkan layers, which the Vulkan
/// loader puts into every Vulkan instance of the process: the renderer frame interpolation runs on, and the
/// look for an adapter that supports it. The loader is told to leave all implicit layers out.
/// </para>
/// </summary>
internal static partial class ExtensionPointGuard
{
    private const int ProcessExtensionPointDisablePolicy = 6;
    private const uint DisableExtensionPoints = 1;

    // Runs before Main, ahead of the first window: the injection happens on window creation.
    [ModuleInitializer]
    internal static void Apply()
    {
        var flags = DisableExtensionPoints;
        SetProcessMitigationPolicy(ProcessExtensionPointDisablePolicy, ref flags, sizeof(uint));
        Environment.SetEnvironmentVariable("VK_LOADER_LAYERS_DISABLE", "~implicit~");
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessMitigationPolicy(int policy, ref uint flags, nuint length);
}
