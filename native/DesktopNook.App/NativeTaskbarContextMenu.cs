using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;

namespace DesktopNook.App;

// Modern jump lists are immersive CoreWindows and can be absent from EnumWindows.
// Arm on a real right-button-down, place the native jump list before reveal,
// and confirm SystemItemList asynchronously without delaying its first frame.
internal sealed class NativeTaskbarContextMenu : IDisposable
{
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly EventCallback _eventCallback;
    private nint _events, _foreground, _knownMenu, _taskbar;
    private uint _knownProcess;
    private Rect _button;
    private long _expires;
    private bool _released, _placing;
    private readonly DispatcherTimer _expiry = new(DispatcherPriority.Input) { Interval = TimeSpan.FromSeconds(2) };
    private int _generation;
    internal nint LastMenu { get; private set; }
    internal bool Aligned { get; private set; }
    internal string Diagnostic { get; private set; } = "idle";
    internal int EarlyPlacements { get; private set; }
    internal NativeTaskbarContextMenu()
    {
        _eventCallback = OnWindowEvent;
        _expiry.Tick += (_, _) => EndEvents();
    }

    internal void Prepare(nint taskbar, Rect button)
    {
        Cancel(); _taskbar = taskbar; _button = button; _expires = Environment.TickCount64 + 2000;
        EarlyPlacements = 0; _released = false;
        _events = SetWinEventHook(0x8000, 0x8018, 0, _eventCallback, 0, 0, 2);
        _foreground = SetWinEventHook(3, 3, 0, _eventCallback, 0, 0, 2);
        _expiry.Start();
        // A previously validated native jump-list window can be placed while
        // still hidden, before Explorer processes the corresponding button-up.
        if (_knownMenu != 0 && IsWindow(_knownMenu) && GetWindowThreadProcessId(_knownMenu, out uint knownPid) != 0 &&
            knownPid == _knownProcess && Hidden(_knownMenu)) PlaceEarly(_knownMenu);
    }

    internal void Track(nint taskbar, Rect button)
    {
        if (_events == 0 || _taskbar != taskbar || _button != button) Prepare(taskbar, button);
        int generation = _generation;
        _released = true; _expires = Environment.TickCount64 + 1800;
        LastMenu = 0; Aligned = false;
        Diagnostic = "right-click tracked";
        _dispatcher.BeginInvoke(() => _ = WatchAsync(taskbar, button, generation));
    }

    private async Task WatchAsync(nint taskbar, Rect button, int generation)
    {
        try
        {
            var deadline = Environment.TickCount64 + 1800;
            while (generation == _generation && Environment.TickCount64 < deadline)
            {
                nint menu = GetForegroundWindow();
                if (!IsWindowVisible(menu) || !IsShellMenuWindow(menu)) { await Task.Delay(8); continue; }
                Diagnostic = "shell foreground found";
                bool jumpList = await Task.Run(() => HasSystemItems(menu)).WaitAsync(TimeSpan.FromMilliseconds(400));
                if (generation != _generation) return;
                Diagnostic = jumpList ? "system items found" : "system items not found";
                if (!jumpList) { await Task.Delay(16); continue; }
                _knownMenu = menu;
                GetWindowThreadProcessId(menu, out _knownProcess);
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    if (attempt != 0) await Task.Delay(attempt * 60);
                    if (generation != _generation || GetForegroundWindow() != menu || !IsWindowVisible(menu)) return;
                    var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
                    if (!GetWindowRect(menu, out var bounds) || !GetWindowRect(taskbar, out var shell) ||
                        !GetMonitorInfo(MonitorFromWindow(taskbar, 2), ref info)) return;
                    if (bounds.Right - bounds.Left < 80 || bounds.Bottom - bounds.Top < 40) continue;
                    double scale = Math.Max(1, GetDpiForWindow(taskbar) / 96d);
                    var position = NativeTaskbarHover.Place(button, shell.ToRect(), info.Work.ToRect(),
                        new Size(bounds.Right - bounds.Left, bounds.Bottom - bounds.Top), scale);
                    if (Math.Abs(position.X - bounds.Left) > 1 || Math.Abs(position.Y - bounds.Top) > 1)
                        SetWindowPos(menu, 0, (int)Math.Round(position.X), (int)Math.Round(position.Y), 0, 0, 0x4215);
                    LastMenu = menu;
                }
                if (generation == _generation && LastMenu != 0 && GetWindowRect(menu, out var final))
                {
                    Aligned = Math.Abs(final.Left + (final.Right - final.Left) / 2d - (button.Left + button.Width / 2)) <= 3 ||
                        final.Left <= button.Left && final.Right >= button.Right;
                    Diagnostic = Aligned ? "aligned" : "menu moved back";
                }
                return;
            }
            Diagnostic = "no jump list observed: " + Diagnostic;
        }
        catch (Exception error) when (error is TimeoutException or COMException or Win32Exception or InvalidOperationException or ArgumentException)
        { Diagnostic = error.GetType().Name; }
    }

    private void OnWindowEvent(nint hook, uint kind, nint window, int objectId, int child, uint thread, uint time)
    {
        if ((hook != _events && hook != _foreground) || _placing || window == 0 || objectId != 0 || child != 0 || Environment.TickCount64 > _expires) return;
        if (kind == 0x8001 && window == _knownMenu) { _knownMenu = 0; _knownProcess = 0; return; }
        if (kind is not (3 or 0x8000 or 0x8002 or 0x800b or 0x800c or 0x8017 or 0x8018)) return;
        // Only a real taskbar icon right-click arms this short-lived observer.
        // Keep process/class checks on this fast path; UIA validation follows
        // asynchronously and is no longer allowed to delay first positioning.
        if (window != _knownMenu && !_released) return;
        try
        {
            if (!IsShellMenuWindow(window)) return;
            if (!Hidden(window) && (!_released || GetForegroundWindow() != window)) return;
            if (window != _knownMenu)
            {
                var title = new StringBuilder(256); GetWindowText(window, title, title.Capacity);
                string caption = title.ToString();
                if (!caption.Contains("跳转列表", StringComparison.Ordinal) && !caption.Contains("跳轉清單", StringComparison.Ordinal) &&
                    !caption.Contains("jump list", StringComparison.OrdinalIgnoreCase)) return;
            }
            PlaceEarly(window);
        }
        catch (Exception error) when (error is ArgumentException or Win32Exception or InvalidOperationException) { }
    }

    private void PlaceEarly(nint menu)
    {
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (!GetWindowRect(menu, out var bounds) || !GetWindowRect(_taskbar, out var shell) ||
            !GetMonitorInfo(MonitorFromWindow(_taskbar, 2), ref info) || bounds.Right - bounds.Left < 80 || bounds.Bottom - bounds.Top < 40) return;
        var position = NativeTaskbarHover.Place(_button, shell.ToRect(), info.Work.ToRect(),
            new Size(bounds.Right - bounds.Left, bounds.Bottom - bounds.Top), Math.Max(1, GetDpiForWindow(_taskbar) / 96d));
        if (Math.Abs(position.X - bounds.Left) <= 1 && Math.Abs(position.Y - bounds.Top) <= 1) return;
        _placing = true;
        try { if (SetWindowPos(menu, 0, (int)Math.Round(position.X), (int)Math.Round(position.Y), 0, 0, 0x4215)) EarlyPlacements++; }
        finally { _placing = false; }
    }

    private void EndEvents()
    {
        _expiry.Stop(); _expires = 0; _released = false;
        if (_events != 0) UnhookWinEvent(_events);
        if (_foreground != 0) UnhookWinEvent(_foreground);
        _events = _foreground = 0;
    }
    private static bool Hidden(nint menu) => !IsWindowVisible(menu) ||
        DwmGetWindowAttribute(menu, 14, out int cloaked, 4) == 0 && cloaked != 0;

    private static bool IsShellMenuWindow(nint window)
    {
        var name = new StringBuilder(128);
        if (GetClassName(window, name, name.Capacity) == 0 || name.ToString() != "Windows.UI.Core.CoreWindow") return false;
        GetWindowThreadProcessId(window, out uint pid);
        if (pid == 0) return false;
        using var process = Process.GetProcessById((int)pid);
        return process.ProcessName is "ShellExperienceHost" or "ShellHost";
    }

    private static bool HasSystemItems(nint window)
    {
        try
        {
            return AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "SystemItemList")) is not null;
        }
        catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException or ArgumentException)
        { return false; }
    }

    internal void Cancel() { _generation++; EndEvents(); LastMenu = 0; Aligned = false; }
    public void Dispose() { Cancel(); _knownMenu = 0; _knownProcess = 0; GC.KeepAlive(_eventCallback); }
    private delegate void EventCallback(nint hook, uint kind, nint window, int objectId, int child, uint thread, uint time);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint min, uint max, nint module, EventCallback callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint window);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public readonly Rect ToRect() => new(Left, Top, Right - Left, Bottom - Top);
    }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public uint Size; public NativeRect Monitor, Work; public uint Flags; }
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int length);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, StringBuilder name, int length);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out NativeRect rect);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
