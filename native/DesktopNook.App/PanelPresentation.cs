using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace DesktopNook.App;

// Mask our own HWND while its restored viewport and render target are rebuilt.
// Layout readiness alone does not mean the compositor has a complete new frame.
internal sealed class PanelPresentation(Window owner) : IDisposable
{
    private EventHandler? _rendering;
    private readonly DispatcherTimer _timeout = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(350) };
    private Action<bool>? _ready;
    private int _frames, _stage;
    private int _revision;
    private bool _cloaked, _disposed, _starting;
    internal bool Pending => _ready is not null || _stage != 0;
    internal bool Masked => _cloaked;

    internal void Mask()
    {
        if (_disposed) return;
        owner.Opacity = 0;
        nint handle = new WindowInteropHelper(owner).Handle;
        if (handle != 0) { int value = 1; _cloaked = DwmSetWindowAttribute(handle, 13, ref value, 4) == 0; }
    }

    internal void Queue(Action<bool> ready)
    {
        if (_disposed) return;
        Cancel(false); Mask(); _ready = ready; _frames = 0; _stage = 1;
        _rendering = (_, _) =>
        {
            int revision = _revision;
            try
            {
                if (_starting) return;
                if (owner.WindowState == WindowState.Minimized || !owner.IsVisible) { Cancel(true); return; }
                if (_stage == 2) { DwmFlush(); Cancel(true); return; }
                if (!ViewportReady()) { _frames = 0; return; }
                if (++_frames < 2) return;
                Start(true);
            }
            catch { if (revision == _revision) Cancel(true); throw; }
        };
        CompositionTarget.Rendering += _rendering;
        _timeout.Tick -= TimedOut; _timeout.Tick += TimedOut; _timeout.Start();
        owner.InvalidateVisual();
    }

    private bool ViewportReady()
    {
        if (!owner.IsMeasureValid || !owner.IsArrangeValid || owner.ActualWidth <= 1 || owner.ActualHeight <= 1) return false;
        var handle = new WindowInteropHelper(owner).Handle;
        if (!GetWindowRect(handle, out var rect)) return false;
        var dpi = VisualTreeHelper.GetDpi(owner);
        return Math.Abs(rect.Right - rect.Left - owner.ActualWidth * dpi.DpiScaleX) < 2 &&
            Math.Abs(rect.Bottom - rect.Top - owner.ActualHeight * dpi.DpiScaleY) < 2;
    }

    private void Start(bool animate)
    {
        int revision = _revision;
        var action = _ready; _ready = null; _stage = 2; _timeout.Stop();
        _starting = true;
        try { action?.Invoke(animate); }
        catch { if (revision == _revision) Cancel(true); throw; }
        finally { _starting = false; }
        if (_disposed || revision != _revision || _stage != 2) return;
        // Allow a complete frame with the new viewport to reach the render
        // channel before uncloaking on the following rendering callback.
        owner.InvalidateVisual();
        _timeout.Interval = TimeSpan.FromMilliseconds(150); _timeout.Start();
    }

    private void TimedOut(object? sender, EventArgs args)
    {
        int revision = _revision;
        try
        {
            if (_stage == 1 && owner.WindowState == WindowState.Normal) { owner.UpdateLayout(); Start(false); }
            else Cancel(true);
        }
        catch { if (revision == _revision) Cancel(true); throw; }
    }

    internal void Cancel(bool unmask)
    {
        _revision++;
        if (_rendering is not null) CompositionTarget.Rendering -= _rendering;
        _rendering = null; _ready = null; _stage = 0; _timeout.Stop();
        _timeout.Interval = TimeSpan.FromMilliseconds(350);
        if (unmask) owner.Opacity = 1;
        if (unmask && _cloaked)
        {
            int value = 0; DwmSetWindowAttribute(new WindowInteropHelper(owner).Handle, 13, ref value, 4);
            _cloaked = false;
        }
        if (unmask && owner is MainWindow main && StandbyHost.Resuming)
        {
            StandbyHost.FinishReplacement();
            if (StandbyHost.Input is { } input && owner.WindowState == WindowState.Normal)
            {
                StandbyHost.Input = null;
                main.Dispatcher.BeginInvoke(() => main.ResumePanelInput(input), DispatcherPriority.Input);
            }
        }
    }
    public void Dispose() { Cancel(true); _timeout.Tick -= TimedOut; _disposed = true; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint handle, out Rect rect);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint handle, int attribute, ref int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
}
