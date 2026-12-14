using System.ComponentModel;
using System.Runtime.InteropServices;

namespace DesktopNook.App;

// The taskbar needs an HWND, but no WPF composition target while asleep.
internal sealed partial class StandbyWindow : IDisposable
{
    private const uint PopupWithCaptionAndMinimize = 0x80ca0000;
    private const uint AppWindow = 0x40000;
    private const int ShowMinimizedWithoutActivation = 7;
    private readonly nint _window;
    private readonly string? _sandbox;
    private readonly string _icon;
    private readonly bool _closeEndsProcess;
    private readonly SubclassProc _handler;
    private NotificationAreaIcon? _tray;
    private Action? _wake, _quit;
    private nint _smallIcon, _largeIcon;

    internal StandbyWindow(string? sandbox, string icon, bool closeEndsProcess)
    {
        _sandbox = sandbox;
        _icon = icon;
        _closeEndsProcess = closeEndsProcess;
        if (sandbox is null)
            Marshal.ThrowExceptionForHR(SetCurrentProcessExplicitAppUserModelID("DesktopNook.DesktopNook"));
        _handler = WindowMessage;
        _window = CreateWindowExW(AppWindow, "Static", "折页", PopupWithCaptionAndMinimize, 0, 0, 1, 1, 0, 0, 0, 0);
        if (_window == 0 || !SetWindowSubclass(_window, _handler, 1, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if (sandbox is null)
            ShortcutInstaller.SetWindowIdentity(_window, Environment.ProcessPath!, icon.Length == 0 ? null : icon + ",0", attachCleanup: false);
        // This window has no text input. The editor keeps its own IME context.
        ImmAssociateContextEx(_window, 0, 0);
        ExtractIconExW(System.IO.File.Exists(icon) ? icon : Environment.ProcessPath!, 0, out _largeIcon, out _smallIcon, 1);
        if (_smallIcon != 0) SendMessageW(_window, 0x80, 0, _smallIcon);
        if (_largeIcon != 0) SendMessageW(_window, 0x80, 1, _largeIcon);
    }

    internal void Show(Action wake, Action settings, Action quit)
    {
        _wake = wake;
        _quit = quit;
        _tray = new NotificationAreaIcon(_window, _sandbox, () => _expanded, () => true, Toggle, settings, quit);
        if (System.IO.File.Exists(_icon))
        {
            try { _tray.SetThemeIcon(_icon); }
            catch (System.IO.IOException) { /* The executable icon is already registered. */ }
        }
        ShowWindow(_window, ShowMinimizedWithoutActivation);
    }

    private nint WindowMessage(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data)
    {
        if (_tray is not null)
        {
            bool handled = false;
            var result = _tray.WndProc(window, (int)message, wParam, lParam, ref handled);
            if (handled) return result;
        }
        if (HandlePanelMessage(message, wParam, lParam, out var panelResult)) return panelResult;
        if (!_presenting && message == 0x112 && (wParam.ToInt64() & 0xfff0) is 0xf120 or 0xf030)
        {
            Toggle();
            return 0;
        }
        if (message == 0x10)
        {
            if (_closeEndsProcess) _quit?.Invoke(); else if (_expanded) Collapse();
            return 0;
        }
        if (message == 5 && wParam == 0 && !_presenting && !_expanded && IsWindowVisible(window))
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(() =>
            {
                if (!_disposed && !_expanded && !_handoff && IsWindowVisible(window) && !IsIconic(window)) Toggle();
            });
        return DefSubclassProc(window, message, wParam, lParam);
    }

    internal void ReleaseReplacement()
    {
        _handoff = false;
        Dispose();
    }

    private bool _disposed;
    public void Dispose()
    {
        if (_handoff || _disposed) return;
        _disposed = true;
        _tray?.Dispose();
        RemoveWindowSubclass(_window, _handler, 1);
        DestroyWindow(_window);
        if (_smallIcon != 0) DestroyIcon(_smallIcon);
        if (_largeIcon != 0) DestroyIcon(_largeIcon);
    }

    [DllImport("imm32.dll")] private static extern bool ImmAssociateContextEx(nint hwnd, nint context, uint flags);
    private delegate nint SubclassProc(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data);
    [DllImport("comctl32.dll", SetLastError = true)] private static extern bool SetWindowSubclass(nint hwnd, SubclassProc callback, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProc callback, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowExW(
        uint extended, string cls, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint data);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int action);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll")] private static extern nint SendMessageW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint ExtractIconExW(string path, int index, out nint large, out nint small, uint count);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SetCurrentProcessExplicitAppUserModelID(string id);
}
