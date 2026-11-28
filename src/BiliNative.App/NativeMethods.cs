using System.Runtime.InteropServices;

namespace BiliNative.App;

internal static partial class NativeMethods
{
    private static readonly Guid FolderIdDownloads = new("374DE290-123F-4565-9164-39C4925E467B");

    [LibraryImport("user32.dll")]
    internal static partial uint GetDpiForWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    internal static partial nint GetForegroundWindow();

    /// <summary>The key's physical state right now; the high bit is set while it is down.</summary>
    [LibraryImport("user32.dll")]
    internal static partial short GetAsyncKeyState(int virtualKey);

    [LibraryImport("shell32.dll")]
    private static partial int SHGetKnownFolderPath(in Guid rfid, uint dwFlags, nint hToken, out nint ppszPath);

    /// <summary>The user's Downloads known folder (it may have been moved away from the profile).</summary>
    internal static string GetDownloadsFolder()
    {
        var result = SHGetKnownFolderPath(FolderIdDownloads, 0, 0, out var buffer);
        try
        {
            if (result == 0 && Marshal.PtrToStringUni(buffer) is { Length: > 0 } path)
            {
                return path;
            }
        }
        finally
        {
            // The buffer must be freed whether or not the call succeeded.
            Marshal.FreeCoTaskMem(buffer);
        }

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }
}
