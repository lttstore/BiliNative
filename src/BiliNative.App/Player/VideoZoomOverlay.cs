using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Graphics;

namespace BiliNative.App.Player;

/// <summary>
/// Shows the picture of the player window, live, at any place and size on its monitor, above every other window.
/// The fullscreen transition moves this copy between the windowed video area and the whole screen, while the
/// player window itself is fullscreen and off the screen: what is copied is the picture at its largest.
/// The copy is a compositor thumbnail of a rectangle of the player window: the video and whatever is drawn over
/// it there are scaled together by the compositor, and nothing is asked of the video renderer. Around the copy the
/// overlay is black, inside a frame that is clipped to a rectangle of its own.
/// Under the frame the overlay can show a picture of the windowed player window where that window was or will
/// be (<see cref="SetBackdrop"/>): the motion covers and uncovers it as it would the window.
/// While the player window changes between its two states the copy cannot be right in every display frame: the
/// window, the video surface in it and the rectangle the copy is taken from change one after the other. The
/// overlay shows a still of the copy for those frames (<see cref="Freeze"/>, <see cref="Thaw"/>).
/// The overlay lives on a thread of its own, which also runs the motion, one step per display frame.
/// </summary>
internal sealed unsafe partial class VideoZoomOverlay : IDisposable
{
    private const string ClassName = "BiliNativeVideoZoom";
    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_TOPMOST = 0x00000008;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_NOACTIVATE = 0x08000000;
    private const int SW_HIDE = 0;
    private const int SW_SHOWNOACTIVATE = 4;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint WM_PAINT = 0x000F;
    private const uint WM_ERASEBKGND = 0x0014;
    private const uint WM_NCHITTEST = 0x0084;
    private const nint HTTRANSPARENT = -1;
    private const int BLACK_BRUSH = 4;
    private const int IDC_ARROW = 32512;
    private const uint PM_REMOVE = 0x0001;
    private const uint QS_ALLINPUT = 0x04FF;
    private const uint INFINITE = 0xFFFFFFFF;
    private const uint DWMWA_CLOAK = 13;
    private const uint DWM_TNP_RECTDESTINATION = 0x1;
    private const uint DWM_TNP_RECTSOURCE = 0x2;
    private const uint DWM_TNP_VISIBLE = 0x8;
    private const uint DWM_TNP_SOURCECLIENTAREAONLY = 0x10;
    private static readonly nint HWND_TOPMOST = -1;

    /// <summary>The longest the still stands in for a window that is not yet as it stays.</summary>
    private static readonly TimeSpan ThawTimeout = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// The longest the still waits for a playing video to show a new picture: the time between two pictures of
    /// the slowest videos, and all of the wait where the video is paused or shows the same picture again.
    /// </summary>
    private static readonly TimeSpan NewPictureTimeout = TimeSpan.FromMilliseconds(50);

    private static ushort s_classAtom;
    private static readonly object s_classLock = new();

    /// <summary>The overlay of the current thread, for its window procedure.</summary>
    [ThreadStatic]
    private static VideoZoomOverlay? t_current;

    /// <summary>A movement of the frame and of the copy inside it; all rectangles are screen rectangles.</summary>
    /// <param name="Easing">Maps the elapsed part of <paramref name="Duration"/> to the part of the way covered.</param>
    /// <param name="Growing">The frame ends larger than it starts.</param>
    public sealed record Motion(
        RectInt32 FrameFrom, RectInt32 FrameTo, RectInt32 CopyFrom, RectInt32 CopyTo,
        TimeSpan Duration, Func<double, double> Easing, bool Growing);

    private readonly nint _player;
    private readonly RectInt32 _monitor;
    private readonly Thread _thread;
    private readonly ConcurrentQueue<Action> _work = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly ManualResetEventSlim _created = new();
    private volatile bool _stop;

    // The rest belongs to the overlay's thread.
    private nint _window;
    private nint _thumbnail;
    private RectInt32 _source;
    private RectInt32 _frame;
    private RectInt32 _copy;
    private Motion? _motion;
    private Action? _motionEnded;
    private long _motionStart;
    private nint _backdropWindow;
    private PlayerNativeMethods.ClientImage? _backdrop;
    private PlayerNativeMethods.ClientImage? _still;
    private RectInt32 _stillAt;
    private bool _frozen;

    private VideoZoomOverlay(nint player, RectInt32 monitor)
    {
        _player = player;
        _monitor = monitor;
        _thread = new Thread(Run) { IsBackground = true, Name = "video-zoom" };
    }

    /// <summary>
    /// Creates the overlay over <paramref name="monitor"/> (a screen rectangle). Nothing of it shows until
    /// <see cref="Place"/> gives the frame a size.
    /// </summary>
    /// <param name="player">The player window, whose content is copied.</param>
    /// <returns>Null when the overlay could not be made.</returns>
    public static VideoZoomOverlay? Create(nint player, RectInt32 monitor)
    {
        if (monitor.Width <= 0 || monitor.Height <= 0)
        {
            return null;
        }
        var overlay = new VideoZoomOverlay(player, monitor);
        overlay._thread.Start();
        overlay._created.Wait();
        if (overlay._window != 0)
        {
            return overlay;
        }
        overlay._thread.Join();
        return null;
    }

    /// <summary>
    /// The rectangle of the player window that is copied, in pixels of its client area as it is now; returns when
    /// the copy is taken from there.
    /// </summary>
    public void SetSource(RectInt32 source) => Invoke(() =>
    {
        _source = source;
        UpdateThumbnails();
    });

    /// <summary>
    /// Replaces the copy with a still of what it shows now, and returns when the still is on screen; the copy is
    /// off it one display frame later. From then on the player window can change in any way without it showing.
    /// The still is some display frames in the making. A playing video that shows a new picture in that time
    /// goes back to the one before it when the still comes into view.
    /// </summary>
    /// <param name="onNewPicture">
    /// Waits, for <see cref="NewPictureTimeout"/> at most, until the copy has just shown a new picture, so that
    /// the still is in view before the next one. The copy must be at rest.
    /// </param>
    public void Freeze(bool onNewPicture) => Invoke(() => FreezeCopy(onNewPicture));

    /// <summary>
    /// Ends <see cref="Freeze"/>: the copy returns over the still, taken from <paramref name="source"/>. The
    /// player window has to be as it stays by now. Where parts of it take a new size on threads of their own,
    /// the copy waits until <paramref name="settled"/> says they have, for <see cref="ThawTimeout"/> at most.
    /// Returns at once; whatever is asked of the overlay after this is done after it.
    /// </summary>
    /// <param name="settled">Called on the overlay's thread, once per display frame.</param>
    public void Thaw(RectInt32 source, Func<bool> settled) => Post(() =>
    {
        _source = source;
        if (!_frozen)
        {
            UpdateThumbnails();
            return;
        }
        var start = Stopwatch.GetTimestamp();
        while (!settled() && Stopwatch.GetElapsedTime(start) < ThawTimeout)
        {
            PlayerNativeMethods.DwmFlush();
        }
        // The compositor has the window as it is now before it has the copy of it.
        PlayerNativeMethods.DwmFlush();
        _frozen = false;
        // The still stays where it is: the copy can come a display frame late, and covers it from then on, as it
        // only grows from here or leaves with the rest of the overlay.
        UpdateThumbnails();
    });

    private void FreezeCopy(bool onNewPicture)
    {
        // The still is drawn under the copy and comes into view when the copy leaves.
        if (_frozen || _copy.Width <= 0 || _copy.Height <= 0 || !DrawStill())
        {
            return;
        }
        if (onNewPicture && AwaitNewPicture())
        {
            // No time is left to see this still on screen before the copy leaves. Should the copy leave a
            // display frame before it shows, the one drawn before the wait is there.
            DrawStill();
            _frozen = true;
            UpdateThumbnails();
            PlayerNativeMethods.DwmFlush();
            return;
        }
        PlayerNativeMethods.DwmFlush();
        _frozen = true;
        UpdateThumbnails();
    }

    /// <summary>Draws what the screen shows of the copy now into the overlay, under the copy.</summary>
    /// <returns>False when the screen could not be read.</returns>
    private bool DrawStill()
    {
        if (PlayerNativeMethods.ClientImage.CaptureScreen(_copy) is not { } still)
        {
            return false;
        }
        var inPlace = _still is not null && _stillAt.Equals(_copy);
        _still?.Dispose();
        _still = still;
        _stillAt = _copy;
        if (inPlace)
        {
            // Nothing but the still is drawn again where one is replaced by the next.
            var rect = new PlayerNativeMethods.RECT
            {
                Left = _copy.X - _monitor.X,
                Top = _copy.Y - _monitor.Y,
                Right = _copy.X - _monitor.X + _copy.Width,
                Bottom = _copy.Y - _monitor.Y + _copy.Height,
            };
            InvalidateRect(_window, &rect, false);
        }
        else
        {
            InvalidateRect(_window, null, false);
        }
        UpdateWindow(_window);
        return true;
    }

    /// <summary>
    /// Watches a band across the copy until what the screen shows there changes: a playing video has shown its
    /// next picture, and shows it for most of the time between two pictures from here.
    /// </summary>
    /// <returns>False when nothing changed within <see cref="NewPictureTimeout"/>.</returns>
    private bool AwaitNewPicture()
    {
        // Below the middle, where the least is drawn over the video.
        var band = new RectInt32(_copy.X, _copy.Y + _copy.Height * 5 / 8, _copy.Width, Math.Min(4, _copy.Height));
        byte[]? first = null;
        var start = Stopwatch.GetTimestamp();
        // Reading the screen takes a good part of a display frame, which paces the loop.
        do
        {
            using var probe = PlayerNativeMethods.ClientImage.CaptureScreen(band);
            if (probe?.Pixels() is not { } pixels)
            {
                return false;
            }
            if (first is null)
            {
                first = pixels;
            }
            else if (!pixels.AsSpan().SequenceEqual(first))
            {
                return true;
            }
        }
        while (Stopwatch.GetElapsedTime(start) < NewPictureTimeout);
        return false;
    }

    /// <summary>
    /// Shows black in <paramref name="frame"/> and the copy in <paramref name="copy"/>, and returns when both
    /// have been handed to the compositor. The two changes may reach the screen one display frame apart, so they
    /// are made in the order that keeps the copy at least as large as its part of the frame in between.
    /// </summary>
    /// <param name="growing">The frame is larger than it was.</param>
    public void Place(RectInt32 frame, RectInt32 copy, bool growing) => Invoke(() => Show(frame, copy, growing));

    /// <summary>
    /// Shows <paramref name="image"/> at <paramref name="at"/> (a screen rectangle) under the frame and the copy,
    /// and returns when it is on screen. The image has to outlive the overlay.
    /// </summary>
    public void SetBackdrop(PlayerNativeMethods.ClientImage image, RectInt32 at) => Invoke(() =>
    {
        if (_backdropWindow != 0)
        {
            DestroyWindow(_backdropWindow);
            _backdropWindow = 0;
        }
        _backdrop = image;
        fixed (char* className = ClassName)
        {
            _backdropWindow = CreateWindowExW(
                WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
                className, null, WS_POPUP,
                at.X, at.Y, at.Width, at.Height,
                0, 0, GetModuleHandleW(null), null);
        }
        if (_backdropWindow == 0)
        {
            return;
        }
        // Drawn while it is cloaked: a window shows white until it has been painted.
        var cloak = 1;
        DwmSetWindowAttribute(_backdropWindow, DWMWA_CLOAK, &cloak, sizeof(int));
        SetWindowPos(_backdropWindow, _window, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        UpdateWindow(_backdropWindow);
        PlayerNativeMethods.DwmFlush();
        cloak = 0;
        DwmSetWindowAttribute(_backdropWindow, DWMWA_CLOAK, &cloak, sizeof(int));
        PlayerNativeMethods.DwmFlush();
    });

    /// <summary>Takes everything of the overlay off the screen, and returns when that is done.</summary>
    public void Hide() => Invoke(HideWindows);

    /// <summary>
    /// Starts <paramref name="motion"/> and returns. <paramref name="ended"/> is called on the overlay's thread
    /// once the end of the motion is on screen.
    /// </summary>
    public void Animate(Motion motion, Action ended) => Post(() =>
    {
        _motion = motion;
        _motionEnded = ended;
        _motionStart = 0;
    });

    /// <summary>Changes where the motion under way ends.</summary>
    public void Retarget(RectInt32 frameTo, RectInt32 copyTo) => Post(() =>
    {
        if (_motion is { } motion)
        {
            _motion = motion with { FrameTo = frameTo, CopyTo = copyTo };
        }
    });

    public void Dispose()
    {
        if (_stop)
        {
            return;
        }
        _stop = true;
        _wake.Set();
        if (Thread.CurrentThread != _thread)
        {
            _thread.Join();
        }
    }

    private void Post(Action action)
    {
        _work.Enqueue(action);
        _wake.Set();
    }

    private void Invoke(Action action)
    {
        if (_stop)
        {
            return;
        }
        using var done = new ManualResetEventSlim();
        Post(() =>
        {
            action();
            done.Set();
        });
        // The thread drains its queue before it ends, so this does not outlast it.
        done.Wait();
    }

    private void Run()
    {
        CreateWindow();
        _created.Set();
        if (_window == 0)
        {
            return;
        }
        var wake = _wake.SafeWaitHandle.DangerousGetHandle();
        while (!_stop)
        {
            Drain();
            if (_motion is not null)
            {
                Step();
                // One step per display frame.
                PlayerNativeMethods.DwmFlush();
            }
            else
            {
                MsgWaitForMultipleObjects(1, &wake, 0, INFINITE, QS_ALLINPUT);
            }
        }
        Drain();
        // The windows leave first: without its thumbnail the overlay is a black rectangle over the screen.
        HideWindows();
        DwmUnregisterThumbnail(_thumbnail);
        _still?.Dispose();
        if (_backdropWindow != 0)
        {
            DestroyWindow(_backdropWindow);
        }
        DestroyWindow(_window);
        t_current = null;
    }

    private void HideWindows()
    {
        // The backdrop leaves first, from under the frame and the copy: its video area is black, and the two
        // windows can leave the screen one display frame apart.
        if (_backdropWindow != 0 && IsWindowVisible(_backdropWindow))
        {
            ShowWindow(_backdropWindow, SW_HIDE);
            PlayerNativeMethods.DwmFlush();
        }
        ShowWindow(_window, SW_HIDE);
    }

    private void Drain()
    {
        while (_work.TryDequeue(out var action))
        {
            action();
        }
        MSG message;
        while (PeekMessageW(&message, 0, 0, 0, PM_REMOVE))
        {
            DispatchMessageW(&message);
        }
    }

    private void Step()
    {
        var motion = _motion!;
        if (_motionStart == 0)
        {
            _motionStart = Stopwatch.GetTimestamp();
        }
        var progress = Math.Min(1, Stopwatch.GetElapsedTime(_motionStart) / motion.Duration);
        var amount = motion.Easing(progress);
        Show(Between(motion.FrameFrom, motion.FrameTo, amount), Between(motion.CopyFrom, motion.CopyTo, amount), motion.Growing);
        // The taskbar, above all windows until the shell takes it down, is covered and uncovered like the rest
        // of the screen, and comes above the overlay whenever the shell has changed its mind about it.
        SetWindowPos(_window, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        if (_backdropWindow != 0)
        {
            SetWindowPos(_backdropWindow, _window, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
        if (progress >= 1)
        {
            _motion = null;
            PlayerNativeMethods.DwmFlush();
            _motionEnded?.Invoke();
        }
    }

    /// <summary>The rectangle <paramref name="amount"/> of the way from one to the other, edge by edge.</summary>
    private static RectInt32 Between(RectInt32 from, RectInt32 to, double amount)
    {
        var x = (int)Math.Round(from.X + (to.X - from.X) * amount);
        var y = (int)Math.Round(from.Y + (to.Y - from.Y) * amount);
        var right = (int)Math.Round(from.X + from.Width + (to.X + to.Width - from.X - from.Width) * amount);
        var bottom = (int)Math.Round(from.Y + from.Height + (to.Y + to.Height - from.Y - from.Height) * amount);
        return new RectInt32(x, y, right - x, bottom - y);
    }

    private void Show(RectInt32 frame, RectInt32 copy, bool growing)
    {
        if (growing)
        {
            SetCopy(copy);
            SetFrame(frame);
        }
        else
        {
            SetFrame(frame);
            SetCopy(copy);
        }
    }

    private void SetFrame(RectInt32 frame)
    {
        if (frame.Equals(_frame))
        {
            return;
        }
        _frame = frame;
        var left = frame.X - _monitor.X;
        var top = frame.Y - _monitor.Y;
        // The system owns the region from here on. What the region newly takes in is painted again: the window
        // was painted black all over when it was made, but not where the taskbar stood above it, and it would
        // let the taskbar show through there.
        SetWindowRgn(_window, CreateRectRgn(left, top, left + frame.Width, top + frame.Height), true);
    }

    private void SetCopy(RectInt32 copy)
    {
        if (copy.Equals(_copy))
        {
            return;
        }
        _copy = copy;
        UpdateThumbnails();
    }

    private void UpdateThumbnails()
    {
        if (_copy.Width <= 0 || _copy.Height <= 0)
        {
            return;
        }
        var destination = new PlayerNativeMethods.RECT
        {
            Left = _copy.X - _monitor.X,
            Top = _copy.Y - _monitor.Y,
            Right = _copy.X - _monitor.X + _copy.Width,
            Bottom = _copy.Y - _monitor.Y + _copy.Height,
        };
        // The source is given from the corner of the whole window: after the player window has covered the display
        // and gone back, the compositor's own idea of where its client area starts can be out of date.
        var client = default(PlayerNativeMethods.POINT);
        if (_source.Width > 0 && _source.Height > 0
            && PlayerNativeMethods.GetWindowRect(_player, out var window)
            && PlayerNativeMethods.ClientToScreen(_player, ref client))
        {
            var left = client.X - window.Left + _source.X;
            var top = client.Y - window.Top + _source.Y;
            var properties = new DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = DWM_TNP_RECTDESTINATION | DWM_TNP_RECTSOURCE | DWM_TNP_VISIBLE | DWM_TNP_SOURCECLIENTAREAONLY,
                rcDestination = destination,
                rcSource = new PlayerNativeMethods.RECT
                {
                    Left = left,
                    Top = top,
                    Right = left + _source.Width,
                    Bottom = top + _source.Height,
                },
                fVisible = _frozen ? 0 : 1,
                fSourceClientAreaOnly = 0,
            };
            DwmUpdateThumbnailProperties(_thumbnail, &properties);
        }
    }

    private void Paint(nint hwnd, nint dc)
    {
        if (hwnd == _backdropWindow)
        {
            _backdrop?.Draw(dc);
            return;
        }
        if (_still is not { } still)
        {
            Fill(0, 0, _monitor.Width, _monitor.Height);
            return;
        }
        // Black around the still and never across it: the compositor can take the window half-way through the
        // painting, with the copy gone from over the still.
        var left = _stillAt.X - _monitor.X;
        var top = _stillAt.Y - _monitor.Y;
        var right = left + still.Width;
        var bottom = top + still.Height;
        Fill(0, 0, _monitor.Width, top);
        Fill(0, bottom, _monitor.Width, _monitor.Height);
        Fill(0, top, left, bottom);
        Fill(right, top, _monitor.Width, bottom);
        still.Draw(dc, left, top);

        void Fill(int l, int t, int r, int b)
        {
            if (r > l && b > t)
            {
                var rect = new PlayerNativeMethods.RECT { Left = l, Top = t, Right = r, Bottom = b };
                FillRect(dc, &rect, GetStockObject(BLACK_BRUSH));
            }
        }
    }

    private void CreateWindow()
    {
        if (!EnsureClass())
        {
            return;
        }
        nint window;
        fixed (char* className = ClassName)
        {
            window = CreateWindowExW(
                WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
                className, null, WS_POPUP,
                _monitor.X, _monitor.Y, _monitor.Width, _monitor.Height,
                0, 0, GetModuleHandleW(null), null);
        }
        if (window == 0)
        {
            return;
        }
        if (DwmRegisterThumbnail(window, _player, out _thumbnail) < 0)
        {
            DestroyWindow(window);
            return;
        }
        t_current = this;
        _window = window;
        // Painted black all over while it is cloaked, then clipped to nothing: a part of the window that has
        // not been painted yet shows white for a display frame when the region first uncovers it.
        var cloak = 1;
        DwmSetWindowAttribute(window, DWMWA_CLOAK, &cloak, sizeof(int));
        ShowWindow(window, SW_SHOWNOACTIVATE);
        UpdateWindow(window);
        PlayerNativeMethods.DwmFlush();
        SetWindowRgn(window, CreateRectRgn(0, 0, 0, 0), false);
        cloak = 0;
        DwmSetWindowAttribute(window, DWMWA_CLOAK, &cloak, sizeof(int));
    }

    private static bool EnsureClass()
    {
        lock (s_classLock)
        {
            if (s_classAtom != 0)
            {
                return true;
            }
            fixed (char* className = ClassName)
            {
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)sizeof(WNDCLASSEXW),
                    lpfnWndProc = &WndProc,
                    hInstance = GetModuleHandleW(null),
                    hCursor = LoadCursorW(0, IDC_ARROW),
                    lpszClassName = className,
                };
                s_classAtom = RegisterClassExW(&wc);
            }
            return s_classAtom != 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WM_NCHITTEST:
                // Input is not for the overlay.
                return HTTRANSPARENT;
            case WM_ERASEBKGND:
                return 1;
            case WM_PAINT when t_current is { } overlay:
                PAINTSTRUCT paint;
                overlay.Paint(hwnd, BeginPaint(hwnd, &paint));
                EndPaint(hwnd, &paint);
                return 0;
            default:
                return DefWindowProcW(hwnd, msg, wParam, lParam);
        }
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

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public nint hwnd;
        public uint message;
        public nint wParam;
        public nint lParam;
        public uint time;
        public PlayerNativeMethods.POINT pt;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PAINTSTRUCT
    {
        public nint hdc;
        public int fErase;
        public PlayerNativeMethods.RECT rcPaint;
        public int fRestore;
        public int fIncUpdate;
        public fixed byte rgbReserved[32];
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct DWM_THUMBNAIL_PROPERTIES
    {
        public uint dwFlags;
        public PlayerNativeMethods.RECT rcDestination;
        public PlayerNativeMethods.RECT rcSource;
        public byte opacity;
        public int fVisible;
        public int fSourceClientAreaOnly;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial ushort RegisterClassExW(WNDCLASSEXW* wc);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint CreateWindowExW(
        uint exStyle, char* className, char* windowName, uint style, int x, int y, int width, int height,
        nint parent, nint menu, nint instance, void* param);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint hwnd, int command);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UpdateWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool InvalidateRect(nint hwnd, PlayerNativeMethods.RECT* rect, [MarshalAs(UnmanagedType.Bool)] bool erase);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int cx, int cy, uint flags);

    [LibraryImport("user32.dll")]
    private static partial int SetWindowRgn(nint hwnd, nint region, [MarshalAs(UnmanagedType.Bool)] bool redraw);

    [LibraryImport("user32.dll")]
    private static partial nint DefWindowProcW(nint hwnd, uint msg, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial nint LoadCursorW(nint instance, nint name);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PeekMessageW(MSG* message, nint hwnd, uint min, uint max, uint remove);

    [LibraryImport("user32.dll")]
    private static partial nint DispatchMessageW(MSG* message);

    [LibraryImport("user32.dll")]
    private static partial uint MsgWaitForMultipleObjects(uint count, nint* handles, int waitAll, uint milliseconds, uint wakeMask);

    [LibraryImport("user32.dll")]
    private static partial nint BeginPaint(nint hwnd, PAINTSTRUCT* paint);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EndPaint(nint hwnd, PAINTSTRUCT* paint);

    [LibraryImport("user32.dll")]
    private static partial int FillRect(nint dc, PlayerNativeMethods.RECT* rect, nint brush);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateRectRgn(int left, int top, int right, int bottom);

    [LibraryImport("gdi32.dll")]
    private static partial nint GetStockObject(int index);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandleW(string? moduleName);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmRegisterThumbnail(nint destination, nint source, out nint thumbnail);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmUnregisterThumbnail(nint thumbnail);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmUpdateThumbnailProperties(nint thumbnail, DWM_THUMBNAIL_PROPERTIES* properties);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint hwnd, uint attribute, void* value, uint size);
}
