using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace DesktopNook.App;

internal sealed class ContextAppearanceVerification : IDisposable
{
    internal double Now => _watch.Elapsed.TotalMilliseconds;
    internal bool MisplacedWhileHidden(nint window, double since, int left)
    {
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(_events));
        foreach (var item in json.RootElement.EnumerateArray())
            if (item.GetProperty("ms").GetDouble() >= since && item.GetProperty("window").GetInt64() == window.ToInt64() &&
                item.GetProperty("Left").GetInt32() == left && item.GetProperty("cloaked").GetInt32() != 0) return true;
        return false;
    }
    internal bool FirstUncloakedAligned(nint window, double since, System.Windows.Rect button)
    {
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(_events));
        foreach (var item in json.RootElement.EnumerateArray())
        {
            if (item.GetProperty("ms").GetDouble() < since || item.GetProperty("window").GetInt64() != window.ToInt64() ||
                item.GetProperty("kind").GetString() != "8018") continue;
            double center = (item.GetProperty("Left").GetInt32() + item.GetProperty("Right").GetInt32()) / 2d;
            return Math.Abs(center - (button.Left + button.Width / 2)) <= 3 && item.GetProperty("Bottom").GetInt32() <= button.Top;
        }
        return false;
    }
    private readonly string _root;
    private readonly Stopwatch _watch = Stopwatch.StartNew();
    private readonly List<object> _events = [];
    private readonly HashSet<uint> _shell = [];
    private readonly EventCallback _callback;
    private readonly nint _objects, _foreground;
    internal ContextAppearanceVerification(string root)
    {
        _root = root; _callback = OnEvent;
        foreach (string name in new[] { "ShellHost", "ShellExperienceHost" })
            foreach (var process in Process.GetProcessesByName(name))
                using (process) _shell.Add((uint)process.Id);
        _objects = SetWinEventHook(0x8000, 0x8018, 0, _callback, 0, 0, 2);
        _foreground = SetWinEventHook(3, 3, 0, _callback, 0, 0, 2);
        foreach (uint pid in _shell)
        {
            using var process = Process.GetProcessById((int)pid);
            foreach (ProcessThread thread in process.Threads)
                EnumThreadWindows((uint)thread.Id, (window, _) => { Record("existing", window); return true; }, 0);
        }
    }
    private void OnEvent(nint hook, uint kind, nint window, int objectId, int child, uint thread, uint time)
    { if (objectId == 0 && child == 0) Record(kind.ToString("x"), window); }
    private void Record(string kind, nint window)
    {
        GetWindowThreadProcessId(window, out uint pid);
        if (!_shell.Contains(pid))
        {
            try { using var process = Process.GetProcessById((int)pid); if (process.ProcessName is "ShellHost" or "ShellExperienceHost") _shell.Add(pid); }
            catch (ArgumentException) { }
        }
        if (!_shell.Contains(pid) || _events.Count >= 300) return;
        var name = new StringBuilder(100); GetClassName(window, name, name.Capacity);
        if (name.ToString() != "Windows.UI.Core.CoreWindow" || !GetWindowRect(window, out var bounds)) return;
        var title = new StringBuilder(128); GetWindowText(window, title, title.Capacity);
        DwmGetWindowAttribute(window, 14, out int cloaked, 4);
        _events.Add(new { ms = _watch.Elapsed.TotalMilliseconds, kind, window = window.ToInt64(), pid, title = title.ToString(),
            visible = IsWindowVisible(window), foreground = GetForegroundWindow() == window, cloaked,
            bounds.Left, bounds.Top, bounds.Right, bounds.Bottom });
    }
    public void Dispose()
    {
        if (_objects != 0) UnhookWinEvent(_objects);
        if (_foreground != 0) UnhookWinEvent(_foreground);
        File.WriteAllText(Path.Combine(_root, "context-appearance-events.json"), JsonSerializer.Serialize(_events, new JsonSerializerOptions { WriteIndented = true }));
        GC.KeepAlive(_callback);
    }
    private delegate void EventCallback(nint hook, uint kind, nint window, int objectId, int child, uint thread, uint time);
    private delegate bool EnumCallback(nint window, nint data);
    [StructLayout(LayoutKind.Sequential)] private struct Bounds { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint min, uint max, nint module, EventCallback callback, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, EnumCallback callback, nint data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder text, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, StringBuilder text, int count);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Bounds bounds);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint handle, int attribute, out int value, int size);
}
