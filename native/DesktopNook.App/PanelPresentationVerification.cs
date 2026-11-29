using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DesktopNook.App;

internal static class PanelPresentationVerification
{
    private sealed record Frame(double Ms, BitmapSource Image, Bounds Window, int Cloaked);
    internal static async Task Run(MainWindow owner, string root)
    {
        var results = new List<object>(); string? failure = null;
        MotionVisibilityVerification.NeutralBackdrop? backdrop = null;
        try
        {
            owner.KeepOpenForVerification = true; owner.HoldVisibleForMotionProbe = true;
            owner.SelectWindowSize(1.25); ThemePalette.Apply("light", "glass"); UiMotion.Configure("on");
            for (int i = 0; i < 6; i++)
            {
                string path = Path.Combine(App.Store.DesktopRoots[0], "首帧入口" + i + ".url");
                File.WriteAllText(path, "[InternetShortcut]\r\nURL=https://example.invalid/\r\n"); App.Store.Collect(path, "office");
            }
            owner.Render(); owner.ShowPanel(); await Task.Delay(1200);
            var handle = new WindowInteropHelper(owner).Handle;
            TaskbarPlacement.Apply(owner, TaskbarPlacement.Fallback(), owner.PreferredWindowSize);
            await Task.Delay(200);
            backdrop = new(TaskbarPlacement.WorkArea(owner), VisualTreeHelper.GetDpi(owner).DpiScaleX);
            SetWindowPos(handle, -1, 0, 0, 0, 0, 0x43);
            SetWindowPos(backdrop.Handle, handle, 0, 0, 0, 0, 0x13);
            GetWindowRect(handle, out var target);
            foreach (var style in new[] { PanelEffect.Aperture, PanelEffect.Shutters })
                foreach (bool cold in new[] { false, true })
                {
                    owner.SelectPanelEffect(style); owner.WindowState = WindowState.Minimized;
                    await Task.Delay(cold ? 5600 : 200);
                    string name = style + (cold ? "-cold-native" : "-warm");
                    // Capture on a separate thread: synchronous restore/layout
                    // work must not hide the very first on-screen frames.
                    var clock = Stopwatch.StartNew();
                    var capture = Task.Run(async () =>
                    {
                        var frames = new List<Frame>();
                        for (int n = 0; n < 32; n++)
                        {
                            frames.Add(Capture(handle, target, clock.Elapsed.TotalMilliseconds));
                            await Task.Delay(n < 16 ? 8 : 24);
                        }
                        return frames;
                    });
                    await Task.Delay(20);
                    if (cold) SendMessage(handle, 0x112, 0xf120, 0); else owner.ShowPanel();
                    var sampled = await capture; await Task.Delay(650);
                    sampled.Add(Capture(handle, target, clock.Elapsed.TotalMilliseconds));
                    var measurements = sampled.Select(frame => Analyze(frame, target)).ToArray();
                    bool cornerOnly = measurements.Any(item => item.CornerOnly);
                    foreach (int index in new[] { 0, Array.FindIndex(measurements, item => item.Pixels > 80), sampled.Count - 1 }.Where(index => index >= 0).Distinct())
                    {
                        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(sampled[index].Image));
                        using var file = File.Create(Path.Combine(root, name + "-" + index + ".png")); png.Save(file);
                    }
                    results.Add(new { name, cornerOnly, frames = measurements, windowOpacity = owner.Opacity,
                        surfaceOpacity = owner.Surface.Opacity, active = owner.PanelMotion.Active, owner.PanelMotion.Failure });
                    var settled = measurements[^1];
                    if (cornerOnly || settled.Cloaked != 0 || settled.Width < sampled[^1].Image.PixelWidth * .8 ||
                        settled.Height < sampled[^1].Image.PixelHeight * .8 || owner.Opacity != 1 || owner.Surface.Opacity != 1 ||
                        owner.PanelMotion.Active || owner.PanelMotion.Failure is not null)
                        throw new Exception("Incomplete first frame or restore did not settle: " + name);
                }
        }
        catch (Exception error) { failure = error.ToString(); }
        finally
        {
            backdrop?.Dispose();
            File.WriteAllText(Path.Combine(root, "panel-presentation-verification.json"), JsonSerializer.Serialize(new
                { success = failure is null, results, failure }, new JsonSerializerOptions { WriteIndented = true, IncludeFields = true }));
            Application.Current.Shutdown(failure is null ? 0 : 1);
        }
    }
    private sealed record Measurement(double Ms, int Left, int Top, int Width, int Height, int Pixels, bool CornerOnly, Bounds NativeWindow, int Cloaked);
    private static Measurement Analyze(Frame frame, Bounds target)
    {
        int w = frame.Image.PixelWidth, h = frame.Image.PixelHeight;
        var pixels = new byte[w * h * 4]; frame.Image.CopyPixels(pixels, w * 4, 0);
        int left = w, top = h, right = -1, bottom = -1, count = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int p = (y * w + x) * 4;
                if (Math.Abs(pixels[p] - 234) + Math.Abs(pixels[p + 1] - 225) + Math.Abs(pixels[p + 2] - 218) < 36) continue;
                count++; left = Math.Min(left, x); top = Math.Min(top, y); right = Math.Max(right, x); bottom = Math.Max(bottom, y);
            }
        int width = Math.Max(0, right - left + 1), height = Math.Max(0, bottom - top + 1);
        bool corner = count > 80 && width < w * .65 && right < w * .7 && bottom < h * .7;
        return new(frame.Ms, left, top, width, height, count, corner, frame.Window, frame.Cloaked);
    }
    private static Frame Capture(nint window, Bounds bounds, double ms)
    {
        int w = Math.Max(1, (bounds.Right - bounds.Left) / 3), h = Math.Max(1, (bounds.Bottom - bounds.Top) / 3);
        nint screen = GetDC(0), dc = CreateCompatibleDC(screen), bitmap = CreateCompatibleBitmap(screen, w, h), previous = SelectObject(dc, bitmap);
        try
        {
            SetStretchBltMode(dc, 4);
            if (!StretchBlt(dc, 0, 0, w, h, screen, bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top, 0x40cc0020))
                throw new IOException("Cannot capture presentation frames");
            var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); image.Freeze();
            GetWindowRect(window, out var rect); DwmGetWindowAttribute(window, 14, out int cloaked, 4);
            return new(ms, image, rect, cloaked);
        }
        finally { SelectObject(dc, previous); DeleteObject(bitmap); DeleteDC(dc); ReleaseDC(0, screen); }
    }
    [StructLayout(LayoutKind.Sequential)] internal struct Bounds { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint h, out Bounds b);
    [DllImport("user32.dll")] private static extern nint SendMessage(nint h, int message, nint wp, nint lp);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int height, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint h, int attribute, out int value, int size);
    [DllImport("user32.dll")] private static extern nint GetDC(nint h);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint h, nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint h);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint h, int w, int height);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint h, nint value);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint h);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint h);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(nint h, int mode);
    [DllImport("gdi32.dll")] private static extern bool StretchBlt(nint dest, int x, int y, int w, int h, nint src, int sx, int sy, int sw, int sh, uint flags);
}
