using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BiliNative.App.Services;
using Microsoft.Win32;

namespace BiliNative.App.Player;

/// <summary>
/// Buttons under the player window's preview in the taskbar (ITaskbarList3 thumbnail toolbar): 上一集, 播放/暂停 and
/// 下一集 for a collection or a video of several parts, 快退 and 快进 for a single video. They follow the playback state
/// and the episode the window is on, and draw their glyphs for the light or dark taskbar.
/// </summary>
internal sealed unsafe partial class TaskbarThumbnailButtons : IDisposable
{
    private const uint PreviousId = 1;
    private const uint PlayId = 2;
    private const uint NextId = 3;

    /// <summary>How far 快退 and 快进 move, in seconds.</summary>
    private const double SeekSeconds = 10;

    private const nuint SubclassId = 0x7462; // "tb"

    private const uint WM_SHOWWINDOW = 0x0018;
    private const uint WM_COMMAND = 0x0111;
    private const uint WM_SETTINGCHANGE = 0x001A;
    private const int THBN_CLICKED = 0x1800;

    private const uint THB_ICON = 0x2;
    private const uint THB_TOOLTIP = 0x4;
    private const uint THB_FLAGS = 0x8;
    private const uint THBF_ENABLED = 0x0;
    private const uint THBF_DISABLED = 0x1;

    private static readonly Guid TaskbarListClass = new("56FDF344-FD6D-11d0-958A-006097C9A090");
    private static readonly Guid TaskbarList3 = new("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF");

    /// <summary>Sent to a window once the taskbar has made its button, also again after Explorer restarts.</summary>
    private static readonly uint TaskbarButtonCreated = RegisterWindowMessageW("TaskbarButtonCreated");

    private readonly nint _hwnd;
    private readonly PlayerViewModel _vm;
    private GCHandle _self;
    private nint _taskbar;

    /// <summary>The window has its taskbar button: from TaskbarButtonCreated until the window hides.</summary>
    private bool _buttonReady;
    private bool _added;
    private ButtonState? _shown;
    private GlyphSet? _glyphs;

    public TaskbarThumbnailButtons(nint hwnd, PlayerViewModel vm)
    {
        _hwnd = hwnd;
        _vm = vm;
        _self = GCHandle.Alloc(this);
        _buttonReady = IsWindowVisible(hwnd);
        SetWindowSubclass(hwnd, &SubclassProc, SubclassId, (nuint)GCHandle.ToIntPtr(_self));
        vm.PropertyChanged += OnViewModelChanged;
    }

    public void Dispose()
    {
        _vm.PropertyChanged -= OnViewModelChanged;
        if (_self.IsAllocated)
        {
            RemoveWindowSubclass(_hwnd, &SubclassProc, SubclassId);
            _self.Free();
        }
        if (_taskbar != 0)
        {
            ((delegate* unmanaged[Stdcall]<nint, uint>)(*(void***)_taskbar)[2])(_taskbar);
            _taskbar = 0;
        }
        _glyphs?.Dispose();
        _glyphs = null;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerViewModel.IsPlaying):
            case nameof(PlayerViewModel.Request):
            case nameof(PlayerViewModel.Detail):
            case nameof(PlayerViewModel.CurrentCid):
            case nameof(PlayerViewModel.Duration):
            case nameof(PlayerViewModel.Episodes):
            case nameof(PlayerViewModel.EpisodeIndex):
                Update();
                break;
        }
    }

    private void OnButtonCreated()
    {
        // A new taskbar button has no thumbnail toolbar yet: the buttons go on it again.
        _buttonReady = true;
        _added = false;
        _shown = null;
        Update();
    }

    /// <summary>A hidden window loses its taskbar button; the one it gets when shown again is a new one.</summary>
    private void OnHidden()
    {
        _buttonReady = false;
        _added = false;
        _shown = null;
    }

    private void OnClicked(uint id)
    {
        var episodes = _vm.Episodes is not null;
        switch (id)
        {
            case PlayId when _vm.Request is not null:
                _vm.TogglePlay();
                break;
            case PreviousId when episodes:
                _vm.MoveEpisode(-1);
                break;
            case PreviousId when _vm.Duration > 0:
                _vm.SeekBy(-SeekSeconds);
                break;
            case NextId when episodes:
                _vm.MoveEpisode(1);
                break;
            case NextId when _vm.Duration > 0:
                _vm.SeekBy(SeekSeconds);
                break;
        }
    }

    /// <summary>Puts the buttons on the taskbar button, or brings them in line with the playback state.</summary>
    private void Update()
    {
        if (!_buttonReady)
        {
            // The buttons go on once the taskbar has made the window's button.
            return;
        }
        var episodes = _vm.Episodes is not null;
        var seekable = _vm.Duration > 0;
        var state = new ButtonState(
            Playing: _vm.IsPlaying,
            CanPlay: _vm.Request is not null,
            Episodes: episodes,
            CanPrevious: episodes ? _vm.CanMoveEpisode(-1) : seekable,
            CanNext: episodes ? _vm.CanMoveEpisode(1) : seekable,
            LightTaskbar: IsTaskbarLight());
        if (_added && state == _shown)
        {
            return;
        }
        if (!EnsureTaskbar())
        {
            return;
        }
        var glyphs = _glyphs;
        if (glyphs is null || glyphs.Light != state.LightTaskbar)
        {
            _glyphs = new GlyphSet(state.LightTaskbar, GetSystemMetricsForDpi(SM_CXSMICON, GetDpiForSystem()));
        }

        var buttons = stackalloc ThumbButton[3];
        Fill(ref buttons[0], PreviousId, state.Episodes ? _glyphs!.Previous : _glyphs!.Rewind,
            state.Episodes ? "上一集" : $"快退 {SeekSeconds:0} 秒", state.CanPrevious);
        Fill(ref buttons[1], PlayId, state.Playing ? _glyphs.Pause : _glyphs.Play, state.Playing ? "暂停" : "播放", state.CanPlay);
        Fill(ref buttons[2], NextId, state.Episodes ? _glyphs.Next : _glyphs.Forward,
            state.Episodes ? "下一集" : $"快进 {SeekSeconds:0} 秒", state.CanNext);

        // ITaskbarList3::ThumbBarAddButtons (the first time on a taskbar button) or ::ThumbBarUpdateButtons.
        var slot = _added ? 16 : 15;
        var call = (delegate* unmanaged[Stdcall]<nint, nint, uint, ThumbButton*, int>)(*(void***)_taskbar)[slot];
        var result = call(_taskbar, _hwnd, 3, buttons);
        if (result < 0)
        {
            AppLog.Write("taskbar", $"thumbnail buttons failed: 0x{result:X8}");
            return;
        }
        _added = true;
        _shown = state;
        // The taskbar has drawn the new glyphs; the ones they replace are no longer shown.
        if (glyphs is not null && !ReferenceEquals(glyphs, _glyphs))
        {
            glyphs.Dispose();
        }
    }

    private static void Fill(ref ThumbButton button, uint id, nint icon, string tip, bool enabled)
    {
        button.Mask = THB_ICON | THB_TOOLTIP | THB_FLAGS;
        button.Id = id;
        button.Icon = icon;
        button.Flags = enabled ? THBF_ENABLED : THBF_DISABLED;
        var length = Math.Min(tip.Length, ThumbButton.TipLength - 1);
        fixed (char* target = button.Tip)
        {
            tip.AsSpan(0, length).CopyTo(new Span<char>(target, ThumbButton.TipLength));
            target[length] = '\0';
        }
    }

    private bool EnsureTaskbar()
    {
        if (_taskbar != 0)
        {
            return true;
        }
        const uint CLSCTX_INPROC_SERVER = 1;
        if (CoCreateInstance(TaskbarListClass, 0, CLSCTX_INPROC_SERVER, TaskbarList3, out var instance) < 0 || instance == 0)
        {
            AppLog.Write("taskbar", "ITaskbarList3 is not available");
            return false;
        }
        // ITaskbarList::HrInit
        if (((delegate* unmanaged[Stdcall]<nint, int>)(*(void***)instance)[3])(instance) < 0)
        {
            ((delegate* unmanaged[Stdcall]<nint, uint>)(*(void***)instance)[2])(instance);
            return false;
        }
        _taskbar = instance;
        return true;
    }

    /// <summary>The taskbar and its previews are drawn light: the 「Windows 模式」 of the personalization settings.</summary>
    private static bool IsTaskbarLight() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) is int and not 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint SubclassProc(nint hwnd, uint msg, nint wParam, nint lParam, nuint id, nuint data)
    {
        try
        {
            if (GCHandle.FromIntPtr((nint)data).Target is TaskbarThumbnailButtons self)
            {
                if (msg == TaskbarButtonCreated)
                {
                    self.OnButtonCreated();
                }
                else if (msg == WM_COMMAND && (int)((wParam >> 16) & 0xFFFF) == THBN_CLICKED)
                {
                    self.OnClicked((uint)(wParam & 0xFFFF));
                    return 0;
                }
                else if (msg == WM_SHOWWINDOW && wParam == 0)
                {
                    self.OnHidden();
                }
                else if (msg == WM_SETTINGCHANGE)
                {
                    // The light or dark taskbar may have changed.
                    self.Update();
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Nothing may leave a window procedure.
            AppLog.Write("taskbar", $"thumbnail buttons: {ex.Message}");
        }
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    private readonly record struct ButtonState(bool Playing, bool CanPlay, bool Episodes, bool CanPrevious, bool CanNext, bool LightTaskbar);

    /// <summary>THUMBBUTTON.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ThumbButton
    {
        public const int TipLength = 260;

        public uint Mask;
        public uint Id;
        public uint Bitmap;
        public nint Icon;
        public fixed char Tip[TipLength];
        public uint Flags;
    }

    /// <summary>The six glyphs of the buttons as icons, in the colour that reads on the taskbar.</summary>
    private sealed class GlyphSet : IDisposable
    {
        public GlyphSet(bool light, int size)
        {
            Light = light;
            // Near black on the light taskbar, white on the dark one.
            var color = light ? 0x1F1F1Fu : 0xFFFFFFu;
            Play = DrawIcon(size, color, [[new(5, 3), new(13, 8), new(5, 13)]]);
            Pause = DrawIcon(size, color, [Rect(4, 3, 7, 13), Rect(9, 3, 12, 13)]);
            Previous = DrawIcon(size, color, [Rect(3, 3, 5, 13), [new(13, 3), new(13, 13), new(6, 8)]]);
            Next = DrawIcon(size, color, [Rect(11, 3, 13, 13), [new(3, 3), new(10, 8), new(3, 13)]]);
            Rewind = DrawIcon(size, color, [[new(8, 3.5), new(8, 12.5), new(1.5, 8)], [new(14.5, 3.5), new(14.5, 12.5), new(8, 8)]]);
            Forward = DrawIcon(size, color, [[new(1.5, 3.5), new(8, 8), new(1.5, 12.5)], [new(8, 3.5), new(14.5, 8), new(8, 12.5)]]);
        }

        public bool Light { get; }

        public nint Play { get; }

        public nint Pause { get; }

        public nint Previous { get; }

        public nint Next { get; }

        public nint Rewind { get; }

        public nint Forward { get; }

        public void Dispose()
        {
            foreach (var icon in (ReadOnlySpan<nint>)[Play, Pause, Previous, Next, Rewind, Forward])
            {
                if (icon != 0)
                {
                    DestroyIcon(icon);
                }
            }
        }

        private static GlyphPoint[] Rect(double left, double top, double right, double bottom) =>
            [new(left, top), new(right, top), new(right, bottom), new(left, bottom)];

        /// <summary>
        /// Fills convex <paramref name="shapes"/>, laid out on a 16 by 16 grid, into a square icon of
        /// <paramref name="size"/> pixels, smoothing the edges with 4 by 4 samples a pixel.
        /// </summary>
        private static nint DrawIcon(int size, uint rgb, GlyphPoint[][] shapes)
        {
            const int Samples = 4;
            var scale = size / 16.0;
            var header = new BitmapInfoHeader
            {
                Size = (uint)sizeof(BitmapInfoHeader),
                Width = size,
                Height = -size, // top-down rows
                Planes = 1,
                BitCount = 32,
            };
            var color = CreateDIBSection(0, &header, 0, out var bits, 0, 0);
            if (color == 0)
            {
                return 0;
            }
            var pixels = new Span<uint>((void*)bits, size * size);
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var covered = 0;
                    for (var sy = 0; sy < Samples; sy++)
                    {
                        for (var sx = 0; sx < Samples; sx++)
                        {
                            var point = new GlyphPoint((x + (sx + 0.5) / Samples) / scale, (y + (sy + 0.5) / Samples) / scale);
                            foreach (var shape in shapes)
                            {
                                if (Contains(shape, point))
                                {
                                    covered++;
                                    break;
                                }
                            }
                        }
                    }
                    var alpha = (uint)(covered * 255 / (Samples * Samples));
                    pixels[y * size + x] = alpha == 0 ? 0 : alpha << 24 | rgb;
                }
            }
            // The colour bitmap carries the alpha; the mask is all zeros, in rows of whole 16-bit words.
            var maskBits = new byte[(size + 15) / 16 * 2 * size];
            nint mask;
            fixed (byte* maskData = maskBits)
            {
                mask = CreateBitmap(size, size, 1, 1, maskData);
            }
            var info = new IconInfo { IsIcon = 1, Mask = mask, Color = color };
            var icon = CreateIconIndirect(&info);
            DeleteObject(mask);
            DeleteObject(color);
            return icon;
        }

        /// <summary>Whether <paramref name="point"/> lies inside the convex polygon <paramref name="shape"/>, either winding.</summary>
        private static bool Contains(GlyphPoint[] shape, GlyphPoint point)
        {
            var sign = 0;
            for (var i = 0; i < shape.Length; i++)
            {
                var a = shape[i];
                var b = shape[(i + 1) % shape.Length];
                var cross = (b.X - a.X) * (point.Y - a.Y) - (b.Y - a.Y) * (point.X - a.X);
                var side = Math.Sign(cross);
                if (side == 0)
                {
                    continue;
                }
                if (sign == 0)
                {
                    sign = side;
                }
                else if (side != sign)
                {
                    return false;
                }
            }
            return true;
        }
    }

    private readonly record struct GlyphPoint(double X, double Y);

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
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
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public int IsIcon;
        public uint HotspotX;
        public uint HotspotY;
        public nint Mask;
        public nint Color;
    }

    private const int SM_CXSMICON = 49;

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterWindowMessageW(string name);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetricsForDpi(int index, uint dpi);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForSystem();

    [LibraryImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowSubclass(
        nint hwnd, delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nuint, nuint, nint> proc, nuint id, nuint data);

    [LibraryImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RemoveWindowSubclass(
        nint hwnd, delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nuint, nuint, nint> proc, nuint id);

    [LibraryImport("comctl32.dll")]
    private static partial nint DefSubclassProc(nint hwnd, uint msg, nint wParam, nint lParam);

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid classId, nint outer, uint context, in Guid interfaceId, out nint instance);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateDIBSection(nint dc, BitmapInfoHeader* info, uint usage, out nint bits, nint section, uint offset);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateBitmap(int width, int height, uint planes, uint bitCount, void* bits);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint handle);

    [LibraryImport("user32.dll")]
    private static partial nint CreateIconIndirect(IconInfo* info);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint icon);
}
