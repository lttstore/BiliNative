using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Graphics;

namespace BiliNative.App.Player;

/// <summary>
/// Native child window that mpv renders into (passed as <c>wid</c>). It stays at the bottom of the
/// player window's child z-order; the XAML content bridge above it is composited with alpha, so controls
/// draw over the video and transparent XAML areas show it.
/// The surface is never destroyed while the player window lives, so decoding is not torn down when the
/// window is hidden, minimized or occluded.
/// A second window of the same size, the cover, can be put over the surface for a moment: a second player
/// renders into it while the first changes its video stream (see <see cref="BiliNative.Player.QualityBridge"/>). It rests hidden
/// below the surface.
/// </summary>
internal sealed unsafe partial class VideoSurface : IDisposable
{
    private const string ClassName = "BiliNativeVideoSurface";
    private const uint WS_CHILD = 0x40000000;
    private const uint WS_VISIBLE = 0x10000000;
    private const uint WS_CLIPCHILDREN = 0x02000000;
    private const uint WS_EX_NOPARENTNOTIFY = 0x00000004;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint GW_HWNDNEXT = 2;
    private const uint GW_HWNDPREV = 3;
    private const uint GW_CHILD = 5;
    private const uint SWP_NOOWNERZORDER = 0x0200;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint SWP_HIDEWINDOW = 0x0080;
    private const uint SWP_ASYNCWINDOWPOS = 0x4000;
    private const uint WM_NCHITTEST = 0x0084;
    private const nint HTTRANSPARENT = -1;
    private static readonly nint HWND_BOTTOM = 1;

    private static ushort s_classAtom;
    private readonly nint _parent;
    private RectInt32 _bounds;
    private nint _cover;
    private bool _coverRaised;

    public VideoSurface(nint parent)
    {
        EnsureClass();
        _parent = parent;
        Handle = CreateChild(parent, WS_VISIBLE);
        SetWindowPos(Handle, HWND_BOTTOM, 0, 0, 1, 1, SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }

    public nint Handle { get; }

    private static nint CreateChild(nint parent, uint style)
    {
        nint handle;
        fixed (char* className = ClassName)
        {
            handle = CreateWindowExW(
                WS_EX_NOPARENTNOTIFY,
                className,
                null,
                // No WS_CLIPSIBLINGS: the XAML bridge sibling above is composited with alpha over this
                // surface; clipping would cut the video out wherever XAML overlaps it.
                WS_CHILD | WS_CLIPCHILDREN | style,
                0,
                0,
                1,
                1,
                parent,
                0,
                GetModuleHandleW(null),
                null);
        }
        if (handle == 0)
        {
            throw new InvalidOperationException($"CreateWindowEx failed: {Marshal.GetLastPInvokeError()}");
        }
        return handle;
    }

    /// <summary>
    /// The cover window, at the size of the surface and shown underneath it, where nothing of it is seen yet:
    /// whatever renders into it has presented a frame by the time <see cref="RaiseCover"/> brings it up.
    /// </summary>
    public nint PrepareCover()
    {
        if (_cover == 0)
        {
            _cover = CreateChild(_parent, 0);
        }
        _coverRaised = false;
        SetWindowPos(
            _cover, HWND_BOTTOM, _bounds.X, _bounds.Y, Math.Max(1, _bounds.Width), Math.Max(1, _bounds.Height),
            SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_SHOWWINDOW);
        return _cover;
    }

    /// <summary>Puts the cover over the surface (and still under the XAML layer).</summary>
    public void RaiseCover()
    {
        if (_cover == 0 || _coverRaised)
        {
            return;
        }
        _coverRaised = true;
        SetWindowPos(Handle, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }

    /// <summary>Takes the cover away: back under the surface, and hidden.</summary>
    public void DropCover()
    {
        if (_cover == 0)
        {
            return;
        }
        _coverRaised = false;
        SetWindowPos(_cover, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_HIDEWINDOW);
    }

    /// <summary>Current placement in client pixels of the parent.</summary>
    public RectInt32 Bounds => _bounds;

    /// <summary>Places the surface over <paramref name="bounds"/> (client pixels of the parent).</summary>
    public void SetBounds(RectInt32 bounds)
    {
        if (bounds.Equals(_bounds))
        {
            return;
        }
        var resized = bounds.Width != _bounds.Width || bounds.Height != _bounds.Height;
        _bounds = bounds;
        var width = Math.Max(1, bounds.Width);
        var height = Math.Max(1, bounds.Height);
        // The surface stays under everything but a cover that rests below it. Sending it to the very bottom with
        // its new place would put it under that cover, and show the cover instead for some display frames.
        EnsureBottom();
        SetWindowPos(Handle, 0, bounds.X, bounds.Y, width, height, SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_SHOWWINDOW);

        // mpv's own window fills this one but follows its size only when its message loop next runs. Resizing it
        // here, in the same display frame, keeps the whole picture on the surface: the compositor stretches the
        // last frame to the new size until mpv has rendered one at that size. Left to follow a frame later, it
        // would show a corner of the picture, or the picture in a corner, for that frame.
        if (resized && GetWindow(Handle, GW_CHILD) is var child && child != 0)
        {
            SetWindowPos(child, 0, 0, 0, width, height, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
        }
        if (_cover != 0)
        {
            SetWindowPos(_cover, 0, bounds.X, bounds.Y, width, height, SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
            if (resized && GetWindow(_cover, GW_CHILD) is var coverChild && coverChild != 0)
            {
                SetWindowPos(coverChild, 0, 0, 0, width, height, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
            }
        }
    }

    /// <summary>
    /// True when the windows that are rendered into, on the surface and on a raised cover, have the size
    /// <paramref name="size"/>: a renderer's own window follows the size of the window it is in on its own thread.
    /// Can be called from any thread.
    /// </summary>
    public bool IsFitted(SizeInt32 size)
    {
        return Fits(Handle) && (!_coverRaised || _cover == 0 || Fits(_cover));

        bool Fits(nint host) =>
            GetWindow(host, GW_CHILD) is var child && (child == 0
                || (PlayerNativeMethods.GetClientRect(child, out var client)
                    && client.Right == Math.Max(1, size.Width) && client.Bottom == Math.Max(1, size.Height)));
    }

    /// <summary>
    /// Puts the surface back under its siblings when one of them has ended up below it; the XAML layer must stay
    /// above the video for anything drawn over the picture to show.
    /// </summary>
    /// <returns>True when the order had to be restored.</returns>
    public bool EnsureBottom()
    {
        const uint Reorder = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER;
        var below = GetWindow(Handle, GW_HWNDNEXT);
        if (_cover == 0)
        {
            if (below == 0)
            {
                return false;
            }
            SetWindowPos(Handle, HWND_BOTTOM, 0, 0, 0, 0, Reorder);
            return true;
        }

        // The two lowest children are the surface and its cover, the cover on top only while it is raised.
        var (upper, lower) = _coverRaised ? (_cover, Handle) : (Handle, _cover);
        if (GetWindow(upper, GW_HWNDNEXT) == lower && GetWindow(lower, GW_HWNDNEXT) == 0)
        {
            return false;
        }
        // The lower one goes to the bottom first and the upper one is put right above it, so that the two are
        // never the other way round on the way: that would show for a display frame.
        SetWindowPos(lower, HWND_BOTTOM, 0, 0, 0, 0, Reorder);
        var above = GetWindow(lower, GW_HWNDPREV);
        if (above != upper && above != 0)
        {
            // Placed after the window that is to be right above it.
            SetWindowPos(upper, above, 0, 0, 0, 0, Reorder);
        }
        return true;
    }

    public void Dispose()
    {
        if (_cover != 0)
        {
            DestroyWindow(_cover);
        }
        DestroyWindow(Handle);
    }

    private static void EnsureClass()
    {
        if (s_classAtom != 0)
        {
            return;
        }
        fixed (char* className = ClassName)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = &WndProc,
                hInstance = GetModuleHandleW(null),
                hbrBackground = GetStockObject(4 /* BLACK_BRUSH */),
                lpszClassName = className,
            };
            s_classAtom = RegisterClassExW(&wc);
        }
        if (s_classAtom == 0)
        {
            throw new InvalidOperationException($"RegisterClassEx failed: {Marshal.GetLastPInvokeError()}");
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        // Input belongs to the XAML layer above; let hit-testing fall through.
        return msg == WM_NCHITTEST ? HTTRANSPARENT : DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nint> lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public char* lpszMenuName;
        public char* lpszClassName;
        public nint hIconSm;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial ushort RegisterClassExW(WNDCLASSEXW* wc);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint CreateWindowExW(
        uint exStyle, char* className, char* windowName, uint style, int x, int y, int width, int height,
        nint parent, nint menu, nint instance, void* param);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int cx, int cy, uint flags);

    [LibraryImport("user32.dll")]
    private static partial nint GetWindow(nint hwnd, uint command);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial nint DefWindowProcW(nint hwnd, uint msg, nint wParam, nint lParam);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandleW(string? moduleName);

    [LibraryImport("gdi32.dll")]
    private static partial nint GetStockObject(int index);
}
