using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace BiliNative.App.Services;

/// <summary>
/// Keeps third-party DLLs that inject through global window hooks or AppInit out of the process.
/// Frame-rate overlays (RivaTuner Statistics Server, shipped with MSI Afterburner) inject this way and hook the
/// swap chain's Present. On laptops with a sleeping discrete GPU the hook's periodic GPU queries block Present for
/// 100–400 ms every few seconds, which shows as stutter in the video.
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
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessMitigationPolicy(int policy, ref uint flags, nuint length);
}
