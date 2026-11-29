using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace FFXIVPatchParser.Desktop;

internal sealed class MapMouseLook(FrameworkElement surface, Action<Vector> move, Action cancel)
{
    private const int RawInputMessage = 0x00FF;
    private const uint RemoveDevice = 1;
    private const uint ReadRawInput = 0x10000003;
    private const int AbsoluteMotion = 1, VirtualDesktop = 2;
    private const int ScreenWidth = 0, ScreenHeight = 1;
    private const int VirtualLeft = 76, VirtualTop = 77, VirtualWidth = 78, VirtualHeight = 79;
    private static readonly uint deviceSize = (uint)Marshal.SizeOf<RawDevice>();
    private static readonly uint headerSize = (uint)Marshal.SizeOf<RawHeader>();
    private static readonly uint inputSize = (uint)Marshal.SizeOf<RawInput>();

    private HwndSource? source;
    private Window? window;
    private ScreenRect anchor;
    private ScreenRect? previousClip;
    private (nint Device, int X, int Y, bool Virtual)? lastAbsolute;
    private Vector queuedMotion;
    private bool motionScheduled;

    public bool IsActive => source != null;

    public void Start()
    {
        if (IsActive || !surface.IsMouseCaptured || Window.GetWindow(surface) is not { IsActive: true } owner ||
            PresentationSource.FromVisual(surface) is not HwndSource { IsDisposed: false } target ||
            !GetCursorPos(out var point) || !GetClipCursor(out var existingClip)) return;

        // 原始鼠标位移独立于系统指针。把指针锁在按下的像素，拖到屏幕边缘也能继续转动。
        if (!RegisterRawInputDevices(new RawDevice(1, 2, 0, target.Handle), 1, deviceSize)) return;
        anchor = new(point.X, point.Y, point.X + 1, point.Y + 1);
        if (!ClipCursor(in anchor))
        {
            Unregister();
            return;
        }
        var left = GetSystemMetrics(VirtualLeft);
        var top = GetSystemMetrics(VirtualTop);
        var desktop = new ScreenRect(left, top, left + GetSystemMetrics(VirtualWidth), top + GetSystemMetrics(VirtualHeight));
        previousClip = existingClip == desktop ? null : existingClip;
        source = target;
        window = owner;
        try
        {
            target.AddHook(HandleInput);
            target.Disposed += InputLost;
            owner.Deactivated += InputLost;
            surface.AddHandler(Mouse.QueryCursorEvent, new QueryCursorEventHandler(HideCursor), handledEventsToo: true);
            Mouse.UpdateCursor();
        }
        catch (InvalidOperationException)
        {
            Stop();
        }
    }

    public void Stop()
    {
        if (source is not { } target) return;
        source = null;
        TakeMotion();
        if (window is { } owner) owner.Deactivated -= InputLost;
        window = null;
        target.Disposed -= InputLost;
        if (!target.IsDisposed) target.RemoveHook(HandleInput);
        Unregister();
        // 只释放本次拖动设置的裁剪。窗口切换后其他窗口可能已取得指针。
        if ((!GetClipCursor(out var current) || current == anchor) &&
            (previousClip is not { } saved || !ClipCursor(in saved))) ReleaseCursorClip(0);
        previousClip = null;
        lastAbsolute = null;
        surface.RemoveHandler(Mouse.QueryCursorEvent, new QueryCursorEventHandler(HideCursor));
        Mouse.UpdateCursor();
    }

    private static void HideCursor(object sender, QueryCursorEventArgs e)
    {
        e.Cursor = Cursors.None;
        e.Handled = true;
    }

    private void InputLost(object? sender, EventArgs e) => cancel();

    public void FlushMotion()
    {
        var delta = TakeMotion();
        if (IsActive && delta.LengthSquared > 0) move(delta);
    }

    private void RenderMotion(object? sender, EventArgs e) => FlushMotion();

    private Vector TakeMotion()
    {
        if (motionScheduled) CompositionTarget.Rendering -= RenderMotion;
        motionScheduled = false;
        var delta = queuedMotion;
        queuedMotion = default;
        return delta;
    }

    private nint HandleInput(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (IsActive && message == RawInputMessage)
        {
            uint size = inputSize;
            if (GetRawInputData(lParam, ReadRawInput, out var input, ref size, headerSize) == inputSize && input.Header.Type == 0)
            {
                var delta = ScreenDelta(input.Header.Device, input.Mouse.Flags, input.Mouse.X, input.Mouse.Y);
                if (delta.LengthSquared > 0)
                {
                    queuedMotion += delta;
                    if (!motionScheduled)
                    {
                        motionScheduled = true;
                        CompositionTarget.Rendering += RenderMotion;
                    }
                }
            }
        }
        // 让窗口的默认处理释放 WM_INPUT 关联的资源。
        return 0;
    }

    private Vector ScreenDelta(nint device, int flags, int x, int y)
    {
        if ((flags & AbsoluteMotion) == 0)
        {
            lastAbsolute = null;
            return new(x, y);
        }
        var virtualDesktop = (flags & VirtualDesktop) != 0;
        var previous = lastAbsolute;
        lastAbsolute = (device, x, y, virtualDesktop);
        if (previous is not { } last || last.Device != device || last.Virtual != virtualDesktop) return default;
        var width = GetSystemMetrics(virtualDesktop ? VirtualWidth : ScreenWidth);
        var height = GetSystemMetrics(virtualDesktop ? VirtualHeight : ScreenHeight);
        return new(((double)x - last.X) * (Math.Max(1, width) - 1) / 65535,
            ((double)y - last.Y) * (Math.Max(1, height) - 1) / 65535);
    }

    private static void Unregister() => RegisterRawInputDevices(new RawDevice(1, 2, RemoveDevice, 0), 1, deviceSize);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct ScreenPoint(int X, int Y);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct ScreenRect(int Left, int Top, int Right, int Bottom);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct RawDevice(ushort UsagePage, ushort Usage, uint Flags, nint Target);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct RawHeader(uint Type, uint Size, nint Device, nint WParam);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct RawMouse(ushort Flags, uint Buttons, uint RawButtons, int X, int Y, uint ExtraInformation);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct RawInput(RawHeader Header, RawMouse Mouse);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterRawInputDevices(in RawDevice device, uint count, uint size);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetRawInputData(nint input, uint command, out RawInput data, ref uint size, uint headerSize);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out ScreenPoint point);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClipCursor(out ScreenRect rectangle);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClipCursor(in ScreenRect rectangle);
    [DllImport("user32.dll", EntryPoint = "ClipCursor", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCursorClip(nint rectangle);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetSystemMetrics(int index);
}
