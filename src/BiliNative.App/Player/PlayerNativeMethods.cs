using System.Runtime.InteropServices;

namespace BiliNative.App.Player;

internal static partial class PlayerNativeMethods
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetCursorPos(out POINT point);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetWindowRect(nint hwnd, out RECT rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetClientRect(nint hwnd, out RECT rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool ClientToScreen(nint hwnd, ref POINT point);

    private const uint WM_ERASEBKGND = 0x0014;
    private const int BLACK_BRUSH = 4;

    [LibraryImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool SetWindowSubclass(
        nint hwnd, delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nuint, nuint, nint> proc, nuint id, nuint data);

    [LibraryImport("comctl32.dll")]
    private static partial nint DefSubclassProc(nint hwnd, uint msg, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial int FillRect(nint dc, in RECT rect, nint brush);

    [LibraryImport("gdi32.dll")]
    private static partial nint GetStockObject(int index);

    /// <summary>
    /// Makes the window erase its client area with black. The framework erases with the system window colour,
    /// which shows wherever neither the XAML layer nor the video surface covers the window: around the picture,
    /// and for the first frames after the window changes size.
    /// </summary>
    internal static unsafe void EraseWithBlack(nint hwnd) => SetWindowSubclass(hwnd, &BlackEraseProc, 1, 0);

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static nint BlackEraseProc(nint hwnd, uint msg, nint wParam, nint lParam, nuint id, nuint data)
    {
        switch (msg)
        {
            case WM_ERASEBKGND:
                if (GetClientRect(hwnd, out var client))
                {
                    FillRect(wParam, client, GetStockObject(BLACK_BRUSH));
                }
                return 1;
            case WM_WINDOWPOSCHANGED when hwnd == s_followedWindow:
                // The window has its new place and size, and the framework has yet to start on them.
                s_followed?.Invoke();
                break;
            case WM_NCCALCSIZE when hwnd == s_fullScreenWindow && wParam != 0:
                // All of a fullscreen window is client area. The framework would leave a frame around it, and
                // keeps the client area of a maximized window inside the work area of the display.
                return 0;
            case WM_NCHITTEST when hwnd == s_fullScreenWindow:
                // A fullscreen window still has the styles of a window that is sized by its edges.
                var hit = DefSubclassProc(hwnd, msg, wParam, lParam);
                return hit == HTCAPTION || (hit >= HTLEFT && hit <= HTBOTTOMRIGHT) ? HTCLIENT : hit;
            case WM_SYSCOMMAND when hwnd == s_fullScreenWindow:
                // Nor is it moved, sized, maximized or restored from the keyboard; restored from minimized it is.
                var command = wParam & 0xFFF0;
                if (command is SC_SIZE or SC_MOVE or SC_MAXIMIZE || (command == SC_RESTORE && !IsIconic(hwnd)))
                {
                    return 0;
                }
                break;
        }
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    private const uint WM_WINDOWPOSCHANGING = 0x0046;
    private const nint HWND_BOTTOM = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS
    {
        public nint Hwnd;
        public nint InsertAfter;
        public int X;
        public int Y;
        public int Width;
        public int Height;
        public uint Flags;
    }

    /// <summary>
    /// Keeps the XAML layer of the window where it is among the child windows. The framework sends it to the
    /// bottom of them each time it gives it a new size, which puts it under a video surface that belongs below
    /// it: whatever is drawn over the picture is gone until the order is restored, and for some display frames
    /// after that.
    /// </summary>
    /// <returns>False when the window has no XAML layer of its own.</returns>
    internal static unsafe bool KeepContentAboveSiblings(nint hwnd)
    {
        var content = FindWindowExW(hwnd, 0, "Microsoft.UI.Content.DesktopChildSiteBridge", null);
        return content != 0 && SetWindowSubclass(content, &ContentOrderProc, 1, 0);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static unsafe nint ContentOrderProc(nint hwnd, uint msg, nint wParam, nint lParam, nuint id, nuint data)
    {
        if (msg == WM_WINDOWPOSCHANGING && lParam != 0)
        {
            var position = (WINDOWPOS*)lParam;
            if ((position->Flags & SWP_NOZORDER) == 0 && position->InsertAfter == HWND_BOTTOM)
            {
                position->Flags |= SWP_NOZORDER;
            }
        }
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    private const uint WM_WINDOWPOSCHANGED = 0x0047;
    private const uint SRCCOPY = 0x00CC0020;
    private const uint PW_CLIENTONLY = 0x1;
    private const uint PW_RENDERFULLCONTENT = 0x2;

    private static nint s_followedWindow;
    private static Action? s_followed;

    /// <summary>
    /// Has <paramref name="changed"/> called, on the window's thread, each time the window has taken a new place
    /// or size: from inside the change, which that thread goes on working at for many display frames. Null ends
    /// it.
    /// </summary>
    internal static void Follow(nint hwnd, Action? changed)
    {
        s_followed = changed;
        s_followedWindow = changed is null ? 0 : hwnd;
    }

    /// <summary>
    /// A picture of a window's client area as the compositor draws it, child windows included, or of a part of
    /// the screen.
    /// </summary>
    internal sealed class ClientImage : IDisposable
    {
        private nint _dc;
        private nint _bitmap;
        private nint _previous;

        private ClientImage()
        {
        }

        public int Width { get; private init; }

        public int Height { get; private init; }

        /// <summary>
        /// Takes the picture, which takes several display frames. The window need not be in view, and may be
        /// covered.
        /// </summary>
        /// <returns>Null when the picture could not be taken.</returns>
        public static ClientImage? Capture(nint hwnd)
        {
            if (!GetClientRect(hwnd, out var client) || client.Right <= 0 || client.Bottom <= 0)
            {
                return null;
            }
            var screenDc = GetDC(0);
            var image = new ClientImage { Width = client.Right, Height = client.Bottom };
            image._dc = CreateCompatibleDC(screenDc);
            image._bitmap = CreateCompatibleBitmap(screenDc, client.Right, client.Bottom);
            ReleaseDC(0, screenDc);
            if (image._dc != 0 && image._bitmap != 0)
            {
                image._previous = SelectObject(image._dc, image._bitmap);
                if (PrintWindow(hwnd, image._dc, PW_CLIENTONLY | PW_RENDERFULLCONTENT))
                {
                    return image;
                }
            }
            image.Dispose();
            return null;
        }

        /// <summary>Takes a picture of what the screen shows in <paramref name="area"/> (a screen rectangle).</summary>
        /// <returns>Null when the picture could not be taken.</returns>
        public static ClientImage? CaptureScreen(Windows.Graphics.RectInt32 area)
        {
            if (area.Width <= 0 || area.Height <= 0)
            {
                return null;
            }
            var screenDc = GetDC(0);
            var image = new ClientImage { Width = area.Width, Height = area.Height };
            image._dc = CreateCompatibleDC(screenDc);
            image._bitmap = CreateCompatibleBitmap(screenDc, area.Width, area.Height);
            var taken = false;
            if (image._dc != 0 && image._bitmap != 0)
            {
                image._previous = SelectObject(image._dc, image._bitmap);
                taken = BitBlt(image._dc, 0, 0, area.Width, area.Height, screenDc, area.X, area.Y, SRCCOPY);
            }
            ReleaseDC(0, screenDc);
            if (taken)
            {
                return image;
            }
            image.Dispose();
            return null;
        }

        /// <summary>The pixels of the picture, four bytes each, row by row from the top.</summary>
        /// <returns>Null when they could not be read.</returns>
        public unsafe byte[]? Pixels()
        {
            if (_dc == 0 || _bitmap == 0)
            {
                return null;
            }
            // The size is that of the header alone; a negative height asks for the top row first.
            var info = new BITMAPINFO { Size = 40, Width = Width, Height = -Height, Planes = 1, BitCount = 32 };
            var pixels = new byte[Width * Height * 4];
            // A bitmap is read while no device context has it.
            SelectObject(_dc, _previous);
            int rows;
            fixed (byte* bits = pixels)
            {
                rows = GetDIBits(_dc, _bitmap, 0, (uint)Height, bits, &info, 0);
            }
            SelectObject(_dc, _bitmap);
            return rows == Height ? pixels : null;
        }

        /// <summary>Draws the picture with its corner at (<paramref name="x"/>, <paramref name="y"/>).</summary>
        public void Draw(nint dc, int x = 0, int y = 0)
        {
            if (_dc != 0)
            {
                BitBlt(dc, x, y, Width, Height, _dc, 0, 0, SRCCOPY);
            }
        }

        /// <summary>Paints <paramref name="area"/> of the picture black.</summary>
        public void Blacken(Windows.Graphics.RectInt32 area)
        {
            if (_dc != 0)
            {
                FillRect(
                    _dc,
                    new RECT { Left = area.X, Top = area.Y, Right = area.X + area.Width, Bottom = area.Y + area.Height },
                    GetStockObject(BLACK_BRUSH));
            }
        }

        public void Dispose()
        {
            if (_dc != 0)
            {
                if (_previous != 0)
                {
                    SelectObject(_dc, _previous);
                }
                DeleteDC(_dc);
                _dc = 0;
            }
            if (_bitmap != 0)
            {
                DeleteObject(_bitmap);
                _bitmap = 0;
            }
        }
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetDC(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(nint hwnd, nint dc);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PrintWindow(nint hwnd, nint dc, uint flags);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateCompatibleDC(nint dc);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateCompatibleBitmap(nint dc, int width, int height);

    [LibraryImport("gdi32.dll")]
    private static partial nint SelectObject(nint dc, nint obj);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint obj);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(nint dc);

    /// <summary>BITMAPINFOHEADER, with room for the three colour masks some bitmaps are described with.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
        public uint RedMask;
        public uint GreenMask;
        public uint BlueMask;
    }

    [LibraryImport("gdi32.dll")]
    private static unsafe partial int GetDIBits(nint dc, nint bitmap, uint start, uint lines, byte* bits, BITMAPINFO* info, uint usage);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool BitBlt(nint dest, int x, int y, int width, int height, nint source, int sourceX, int sourceY, uint operation);

    /// <summary>Returns once the compositor has put on screen the window changes made so far.</summary>
    [LibraryImport("dwmapi.dll")]
    internal static partial int DwmFlush();

    private const uint DWMWA_TRANSITIONS_FORCEDISABLED = 3;

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint hwnd, uint attribute, in int value, uint size);

    /// <summary>
    /// Turns the system's own animations of the window (maximize, restore) off or back on. They show the window
    /// translucent and scaled for their length, the desktop behind it included.
    /// </summary>
    private const uint DWMWA_CLOAK = 13;

    /// <summary>
    /// Takes the window off the screen, or puts it back, without changing anything else about it: it keeps
    /// drawing, and copies of it keep showing what it draws.
    /// </summary>
    internal static void SetCloaked(nint hwnd, bool cloaked)
        => DwmSetWindowAttribute(hwnd, DWMWA_CLOAK, cloaked ? 1 : 0, sizeof(int));

    internal static void SetSystemTransitions(nint hwnd, bool enabled)
        => DwmSetWindowAttribute(hwnd, DWMWA_TRANSITIONS_FORCEDISABLED, enabled ? 0 : 1, sizeof(int));

    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint SWP_NOOWNERZORDER = 0x0200;
    private const uint WM_NCCALCSIZE = 0x0083;
    private const uint DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const uint DWMWA_BORDER_COLOR = 34;
    private const int DWMWCP_DEFAULT = 0;
    private const int DWMWCP_DONOTROUND = 1;
    private const int DWMWA_COLOR_DEFAULT = unchecked((int)0xFFFFFFFF);
    private const int DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);
    private const uint WM_NCHITTEST = 0x0084;
    private const uint WM_SYSCOMMAND = 0x0112;
    private const nint HTCLIENT = 1;
    private const nint HTCAPTION = 2;
    private const nint HTLEFT = 10;
    private const nint HTBOTTOMRIGHT = 17;
    private const nint SC_SIZE = 0xF000;
    private const nint SC_MOVE = 0xF010;
    private const nint SC_MAXIMIZE = 0xF030;
    private const nint SC_RESTORE = 0xF120;

    private const string NonRudeProperty = "NonRudeHWND";

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetPropW(nint hwnd, string name, nint value);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint RemovePropW(nint hwnd, string name);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags);

    /// <summary>The window whose client area is over a whole display, or 0.</summary>
    private static nint s_fullScreenWindow;

    /// <summary>
    /// Makes the window fullscreen: it goes over <paramref name="display"/> (a screen rectangle) and its client
    /// area is all of it for as long as it stays there. The window keeps its styles and its state, so this is one
    /// move of the window and nothing else: a change of styles or of presenter has the framework lay the window
    /// out more than once, with in-between looks that last several display frames.
    /// </summary>
    internal static void CoverDisplay(nint hwnd, Windows.Graphics.RectInt32 display)
    {
        // The framework marks its windows as never fullscreen for the shell, which then keeps the taskbar above
        // them whatever their size.
        RemovePropW(hwnd, NonRudeProperty);
        // A window that is not maximized has a border line and round corners.
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, DWMWCP_DONOTROUND, sizeof(int));
        DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, DWMWA_COLOR_NONE, sizeof(int));
        s_fullScreenWindow = hwnd;
        SetWindowPos(
            hwnd, 0, display.X, display.Y, display.Width, display.Height,
            SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_FRAMECHANGED);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WINDOWPLACEMENT
    {
        public uint Length;
        public uint Flags;
        public uint ShowCmd;
        public POINT MinPosition;
        public POINT MaxPosition;
        public RECT NormalPosition;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowPlacement(nint hwnd, ref WINDOWPLACEMENT placement);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPlacement(nint hwnd, in WINDOWPLACEMENT placement);

    /// <summary>The window's state and the place it has when it is neither maximized nor minimized.</summary>
    internal static unsafe WINDOWPLACEMENT GetPlacement(nint hwnd)
    {
        var placement = new WINDOWPLACEMENT { Length = (uint)sizeof(WINDOWPLACEMENT) };
        GetWindowPlacement(hwnd, ref placement);
        return placement;
    }

    /// <summary>
    /// Returns a fullscreen window to the state and the place read with <see cref="GetPlacement"/>.
    /// </summary>
    internal static void UncoverDisplay(nint hwnd, in WINDOWPLACEMENT placement)
    {
        const uint SW_SHOWMAXIMIZED = 3;
        EndFullScreen(hwnd);
        if (placement.ShowCmd == SW_SHOWMAXIMIZED)
        {
            // Maximized straight from the display's rectangle: given the placement first, the window would show
            // at its restored place for several display frames. The placement then only sets that place.
            ShowWindow(hwnd, (int)SW_SHOWMAXIMIZED);
        }
        SetWindowPlacement(hwnd, placement);
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint hwnd, int command);

    private static void EndFullScreen(nint hwnd)
    {
        s_fullScreenWindow = 0;
        SetPropW(hwnd, NonRudeProperty, 1);
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, DWMWCP_DEFAULT, sizeof(int));
        DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, DWMWA_COLOR_DEFAULT, sizeof(int));
    }

    /// <summary>Returns a fullscreen window to <paramref name="bounds"/> (a screen rectangle of the whole window).</summary>
    internal static void UncoverDisplay(nint hwnd, Windows.Graphics.RectInt32 bounds)
    {
        EndFullScreen(hwnd);
        SetWindowPos(
            hwnd, 0, bounds.X, bounds.Y, bounds.Width, bounds.Height,
            SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_FRAMECHANGED);
    }

    private static readonly Guid s_taskbarListClass = new("56FDF344-FD6D-11d0-958A-006097C9A090");
    private static readonly Guid s_taskbarList2 = new("602D4995-B13A-429b-A66E-1935E44F4317");
    private static nint s_taskbarList;

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid classId, nint outer, uint context, in Guid interfaceId, out nint instance);

    /// <summary>
    /// Has the shell treat the window as fullscreen whatever its size, or leaves that to the shell's own
    /// detection again. The taskbar stays below the other windows for as long as the active window counts as
    /// fullscreen, and returns above all of them, topmost ones included, when it no longer does.
    /// </summary>
    internal static unsafe void MarkFullScreen(nint hwnd, bool fullScreen)
    {
        if (s_taskbarList == 0)
        {
            const uint CLSCTX_INPROC_SERVER = 1;
            if (CoCreateInstance(s_taskbarListClass, 0, CLSCTX_INPROC_SERVER, s_taskbarList2, out var instance) < 0 || instance == 0)
            {
                return;
            }
            // ITaskbarList::HrInit
            var init = (delegate* unmanaged[Stdcall]<nint, int>)(*(void***)instance)[3];
            if (init(instance) < 0)
            {
                ((delegate* unmanaged[Stdcall]<nint, uint>)(*(void***)instance)[2])(instance);
                return;
            }
            s_taskbarList = instance;
        }
        // ITaskbarList2::MarkFullscreenWindow
        var mark = (delegate* unmanaged[Stdcall]<nint, nint, int, int>)(*(void***)s_taskbarList)[8];
        mark(s_taskbarList, hwnd, fullScreen ? 1 : 0);
    }

    /// <summary>
    /// True while a taskbar on <paramref name="display"/> (a screen rectangle) is above the other windows. The
    /// shell takes it down from there some display frames after the active window has become fullscreen.
    /// </summary>
    internal static bool IsTaskbarOver(Windows.Graphics.RectInt32 display)
    {
        const int GWL_EXSTYLE = -20;
        const long WS_EX_TOPMOST = 0x8;
        foreach (var className in (ReadOnlySpan<string>)["Shell_TrayWnd", "Shell_SecondaryTrayWnd"])
        {
            for (var bar = FindWindowExW(0, 0, className, null); bar != 0; bar = FindWindowExW(0, bar, className, null))
            {
                if (IsWindowVisible(bar) && (GetWindowLongPtrW(bar, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0
                    && GetWindowRect(bar, out var rect)
                    && rect.Left < display.X + display.Width && rect.Right > display.X
                    && rect.Top < display.Y + display.Height && rect.Bottom > display.Y)
                {
                    return true;
                }
            }
        }
        return false;
    }

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindowExW(nint parent, nint after, string className, string? title);

    [LibraryImport("user32.dll")]
    private static partial nint GetWindowLongPtrW(nint hwnd, int index);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint hwnd);

    /// <summary>True while the cursor is inside the window rectangle (client and non-client).</summary>
    private const uint GA_ROOT = 2;

    [LibraryImport("user32.dll")]
    private static partial nint GetAncestor(nint hwnd, uint flags);

    [LibraryImport("user32.dll")]
    private static partial nint WindowFromPoint(POINT point);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    /// <summary>
    /// Whether any of a window can be seen: its top-level window is not minimized, and at its centre or towards
    /// one of its corners the window on top is one of this process.
    /// </summary>
    internal static bool IsOnScreen(nint hwnd)
    {
        if (IsIconic(GetAncestor(hwnd, GA_ROOT)) || !GetWindowRect(hwnd, out var r) || r.Right <= r.Left || r.Bottom <= r.Top)
        {
            return false;
        }
        GetWindowThreadProcessId(hwnd, out var own);
        ReadOnlySpan<(double X, double Y)> spots = [(0.5, 0.5), (0.2, 0.2), (0.8, 0.2), (0.2, 0.8), (0.8, 0.8)];
        foreach (var (x, y) in spots)
        {
            var top = WindowFromPoint(new POINT { X = r.Left + (int)((r.Right - r.Left) * x), Y = r.Top + (int)((r.Bottom - r.Top) * y) });
            if (top != 0 && GetWindowThreadProcessId(top, out var owner) != 0 && owner == own)
            {
                return true;
            }
        }
        return false;
    }

    internal static bool IsCursorOver(nint hwnd)
        => GetCursorPos(out var p)
           && GetWindowRect(hwnd, out var r)
           && p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom;
}
