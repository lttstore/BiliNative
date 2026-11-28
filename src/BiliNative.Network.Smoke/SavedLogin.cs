using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using BiliNative.Network.Session;

namespace BiliNative.Network.Smoke;

/// <summary>
/// Reads the login the app saved (%LOCALAPPDATA%\BiliNative\session.bin, DPAPI, one tab-separated cookie per line).
/// Read only: the file is never written, and cookie values are never printed.
/// </summary>
internal static partial class SavedLogin
{
    public static readonly string StorePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BiliNative", "session.bin");

    public static IReadOnlyList<AuthCookie>? Load()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(StorePath))
        {
            return null;
        }

        var text = Encoding.UTF8.GetString(Unprotect(File.ReadAllBytes(StorePath)));
        var cookies = new List<AuthCookie>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split('\t');
            if (parts.Length == 3 && long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks))
            {
                cookies.Add(new AuthCookie(parts[0], parts[1], ticks == 0 ? null : new DateTime(ticks, DateTimeKind.Utc)));
            }
        }
        return cookies;
    }

    private static byte[] Unprotect(byte[] data)
    {
        var input = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            var source = new DataBlob { Size = (uint)data.Length, Data = input.AddrOfPinnedObject() };
            if (!CryptUnprotectData(ref source, 0, 0, 0, 0, 0, out var result))
            {
                throw new InvalidOperationException($"DPAPI failed: {Marshal.GetLastPInvokeError()}");
            }
            try
            {
                var plain = new byte[result.Size];
                Marshal.Copy(result.Data, plain, 0, plain.Length);
                return plain;
            }
            finally
            {
                LocalFree(result.Data);
            }
        }
        finally
        {
            input.Free();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public uint Size;
        public nint Data;
    }

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptUnprotectData(ref DataBlob dataIn, nint description, nint entropy, nint reserved, nint prompt, uint flags, out DataBlob dataOut);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint handle);
}
