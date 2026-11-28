using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;

namespace BiliNative.App.Controls;

/// <summary>
/// Shows the zoom-in (magnifier) pointer over a picture that opens enlarged, like <c>cursor: zoom-in</c> on the web.
/// </summary>
/// <remarks>
/// Windows has no such system pointer and WinUI takes a custom one only as a cursor resource of a loaded module, so the
/// shape comes from Assets/Cursors/BiliCursors.*.dll, a resource-only library written by tools/gen_cursors.py.
/// </remarks>
public static class ZoomCursor
{
    /// <summary>Resource id of the zoom-in cursor in the library.</summary>
    private const uint ZoomInId = 101;

    private static string? s_modulePath;
    private static bool s_loadTried;

    /// <summary>Gives <paramref name="element"/> the zoom-in pointer; the hand when the cursor library is unavailable.</summary>
    public static T Apply<T>(T element)
        where T : UIElement
    {
        HandCursor.SetCursor(element, Create());
        return element;
    }

    private static InputCursor Create()
    {
        if (ModulePath() is { } path)
        {
            try
            {
                return InputDesktopResourceCursor.CreateFromModule(path, ZoomInId);
            }
            catch (Exception ex) when (ex is COMException or ArgumentException or InvalidOperationException)
            {
                s_modulePath = null;
            }
        }
        return InputSystemCursor.Create(InputSystemCursorShape.Hand);
    }

    /// <summary>Path of the cursor library, which is loaded on first use and stays loaded; null when it cannot be loaded.</summary>
    private static string? ModulePath()
    {
        if (s_loadTried)
        {
            return s_modulePath;
        }
        s_loadTried = true;
        var arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Cursors", $"BiliCursors.{arch}.dll");
        return s_modulePath = NativeLibrary.TryLoad(path, out _) ? path : null;
    }
}
