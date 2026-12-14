using System.Runtime.InteropServices;

namespace DesktopNook.App;

internal sealed partial class StandbyWindow
{
    private LauncherFrame? _panel;
    private bool _expanded, _presenting, _handoff;
    internal bool Expanded => _expanded;
    internal void AwaitReplacement()
    {
        _handoff = true;
        _tray?.Dispose();
        _tray = null;
        SetWindowLongPtrW(_window, ExtendedStyle, (nint)(Layered | 0x80 | 0x08000000));
    }
    private string? _pressed;
    private int _downX, _downY;
    private const uint Layered = 0x80000;
    private const uint Popup = 0x80000000;
    private const int Style = -16, ExtendedStyle = -20;

    internal void SetPanel(LauncherFrame? panel) => _panel = panel;

    internal void Toggle()
    {
        if (_disposed || _handoff || _presenting) return;
        if (_expanded) Collapse();
        else if (!Expand()) _wake?.Invoke();
    }

    private void Collapse()
    {
        _expanded = false;
        _pressed = null;
        ShowWindow(_window, ShowMinimizedWithoutActivation);
    }

    private bool Expand()
    {
        if (_panel is not { } panel || _presenting || !panel.Current) return false;
        var origin = new NativePoint(panel.Left, panel.Top);
        if (MonitorFromPoint(origin, 0) == 0 ||
            MonitorFromPoint(new NativePoint(panel.Left + panel.Width - 1, panel.Top + panel.Height - 1), 0) == 0) return false;
        var size = new NativePoint(panel.Width, panel.Height);
        var zero = new NativePoint();
        var blend = new Blend { Opacity = 255, Format = 1 };
        var header = new Info { Size = 40, Width = panel.Width, Height = -panel.Height, Planes = 1, Bits = 32 };
        nint dc = CreateCompatibleDC(0);
        if (dc == 0) return false;
        nint dib = CreateDIBSection(dc, ref header, 0, out _, panel.Section, LauncherFrame.PixelOffset);
        nint previous = 0;
        _presenting = true;
        try
        {
            if (dib == 0) return false;
            previous = SelectObject(dc, dib);
            if (previous == 0 || previous == -1) return false;
            SetWindowLongPtrW(_window, ExtendedStyle, (nint)(AppWindow | Layered));
            if (IsIconic(_window)) ShowWindow(_window, 9);
            SetWindowLongPtrW(_window, Style, unchecked((nint)(Popup | 0x100a0000)));
            if (!UpdateLayeredWindow(_window, 0, ref origin, ref size, dc, ref zero, 0, ref blend, 2)) return false;
            _expanded = true;
            if (!SetWindowPos(_window, -1, panel.Left, panel.Top, panel.Width, panel.Height, 0x60))
            {
                _expanded = false;
                return false;
            }
            SetForegroundWindow(_window);
            return true;
        }
        finally
        {
            if (previous != 0 && previous != -1) SelectObject(dc, previous);
            if (dib != 0) DeleteObject(dib);
            DeleteDC(dc);
            _presenting = false;
        }
    }

    private bool HandlePanelMessage(uint message, nint wParam, nint lParam, out nint result)
    {
        result = 0;
        if (_handoff || _presenting) return false;
        if (message is 0x7e or 0x2e0 or 0x31a || (message == 0x1a && wParam is 0x2f or 0x43))
        {
            _panel = null;
            if (_expanded) _wake?.Invoke();
            return false;
        }
        if (!_expanded || _panel is not { } panel) return false;
        int x = unchecked((short)(long)lParam);
        int y = unchecked((short)((long)lParam >> 16));
        switch (message)
        {
            case 0x20: // WM_SETCURSOR
                if (GetCursorPos(out var mouse) && panel.ItemAt(mouse.X - panel.Left, mouse.Y - panel.Top) is not null)
                {
                    SetCursor(LoadCursorW(0, 32649));
                    result = 1;
                    return true;
                }
                return false;
            case 0x84: // WM_NCHITTEST
                result = 1;
                return true;
            case 5 when wParam == 1:
                _expanded = false;
                return false;
            case 6 when (wParam.ToInt64() & 0xffff) == 0:
                if (!panel.Pinned && _tray?.PointerOverIcon() != true) Collapse();
                return false;
            case 0x100 when wParam == 27:
                Collapse();
                return true;
            case 0x201:
            case 0x203:
                _downX = x;
                _downY = y;
                _pressed = panel.ItemAt(x, y) ?? string.Empty;
                SetCapture(_window);
                return true;
            case 0x202:
                string? item = _pressed;
                _pressed = null;
                ReleaseCapture();
                if (item is null || !panel.IsOnScreen(x, y)) return true;
                if (!panel.Current) { _wake?.Invoke(); return true; }
                if (item.Length == 0)
                {
                    if (Math.Abs(x - _downX) <= 5 && Math.Abs(y - _downY) <= 5) Promote(message, x, y, wParam);
                    else _wake?.Invoke();
                    return true;
                }
                if (item != panel.ItemAt(x, y)) return true;
                if (item == "minimize" || (item == "close" && !_closeEndsProcess)) { Collapse(); return true; }
                if (item == "close") { _quit?.Invoke(); return true; }
                try
                {
                    panel.Launch(item, _sandbox);
                    if (_expanded) Collapse();
                }
                catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or
                    System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException or
                    System.Text.Json.JsonException or NotSupportedException or COMException)
                {
                    StandbyHost.LaunchFailure = error;
                    _wake?.Invoke();
                }
                return true;
            case 0x205:
                Promote(message, x, y, wParam);
                return true;
            case 0x20a:
                Promote(message, x - panel.Left, y - panel.Top, wParam);
                return true;
            case 0x100 when wParam is 9 or 13 or 32 or 37 or 38 or 39 or 40 or 93:
                Promote(message, 0, 0, wParam);
                return true;
            case 0x200 when _pressed is null && (wParam.ToInt64() & 1) != 0:
                _wake?.Invoke();
                return true;
            case 0x215:
                _pressed = null;
                return false;
            case 0x200 when _pressed is { Length: > 0 } && (wParam.ToInt64() & 1) != 0:
                if (Math.Abs(x - _downX) >= 5 || Math.Abs(y - _downY) >= 5)
                {
                    ReleaseCapture();
                    Promote(message, _downX, _downY, wParam);
                }
                return true;
            default:
                return false;
        }
    }

    private void Promote(uint message, int x, int y, nint value)
    {
        if (_panel is not { } panel) return;
        SetCursor(LoadCursorW(0, 32650));
        if (panel.Current && panel.IsOnScreen(x, y))
            StandbyHost.Input = new(message, x / (double)panel.Width, y / (double)panel.Height, value, panel.ItemAt(x, y), panel.Width, panel.Height);
        _wake?.Invoke();
    }

    [StructLayout(LayoutKind.Sequential)] private readonly record struct NativePoint(int X, int Y);
    [StructLayout(LayoutKind.Sequential)] private struct Blend { public byte Operation, Flags, Opacity, Format; }
    [StructLayout(LayoutKind.Sequential)] private struct Info
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, Bits;
        public uint Compression, SizeImage, XResolution, YResolution, Used, Important;
    }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern nint SetCursor(nint cursor);
    [DllImport("user32.dll")] private static extern nint LoadCursorW(nint instance, nint resource);
    [DllImport("user32.dll")] private static extern nint SetCapture(nint window);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(NativePoint point, uint flags);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint SetWindowLongPtrW(nint hwnd, int index, nint value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(nint hwnd, nint dest, ref NativePoint origin,
        ref NativePoint size, nint source, ref NativePoint zero, uint color, ref Blend blend, uint flags);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint value);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint value);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, ref Info info, uint usage, out nint bits, nint mapping, uint offset);
}
