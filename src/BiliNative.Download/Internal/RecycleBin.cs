using System.Runtime.InteropServices;

namespace BiliNative.Download.Internal;

/// <summary>Moves files to the Recycle Bin with the shell, silently and without confirmation.</summary>
internal static class RecycleBin
{
    private const uint FoDelete = 0x0003;
    private const ushort FofSilent = 0x0004;
    private const ushort FofNoConfirmation = 0x0010;
    private const ushort FofAllowUndo = 0x0040;
    private const ushort FofNoErrorUi = 0x0400;

    /// <summary>Returns true when the file was recycled (or no longer exists).</summary>
    public static bool MoveToRecycleBin(string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
        {
            return true;
        }

        // pFrom is a list of paths terminated by an extra NUL; the allocation adds the final terminator.
        var from = Marshal.StringToHGlobalUni(fullPath + "\0");
        try
        {
            var operation = new ShFileOpStruct
            {
                Func = FoDelete,
                From = from,
                Flags = FofAllowUndo | FofNoConfirmation | FofSilent | FofNoErrorUi,
            };
            var result = SHFileOperationW(ref operation);
            return result == 0 && operation.AnyOperationsAborted == 0 && !File.Exists(fullPath);
        }
        finally
        {
            Marshal.FreeHGlobal(from);
        }
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHFileOperationW(ref ShFileOpStruct fileOp);

    [StructLayout(LayoutKind.Sequential)]
    private struct ShFileOpStruct
    {
        public IntPtr Hwnd;
        public uint Func;
        public IntPtr From;
        public IntPtr To;
        public ushort Flags;
        public int AnyOperationsAborted;
        public IntPtr NameMappings;
        public IntPtr ProgressTitle;
    }
}
