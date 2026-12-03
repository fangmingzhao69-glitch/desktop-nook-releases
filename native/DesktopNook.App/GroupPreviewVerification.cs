using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DesktopNook.App;

internal static class GroupPreviewVerification
{
    private static readonly List<Window> Probes = [];
    internal static void ShowProbe(string root)
    {
        Directory.CreateDirectory(root);
        ShellIntegration.SetAppId($"DesktopNook.GroupVerification.{Environment.ProcessId}");
        var handles = new List<long>();
        for (int i = 1; i <= 3; i++)
        {
            var window = new Window
            {
                Title = $"折页隔离测试窗口 {i}", Width = 270, Height = 150,
                Left = 100 + i * 80, Top = 100 + i * 50, ShowActivated = false,
                Content = new TextBlock { Text = $"多窗口预览测试 {i}", Margin = new Thickness(24), FontSize = 18 }
            };
            window.Show();
            Probes.Add(window);
            var handle = new WindowInteropHelper(window).Handle;
            ShortcutInstaller.SetProbeWindowId(handle, $"DesktopNook.GroupVerification.{Environment.ProcessId}");
            handles.Add(handle.ToInt64());
        }
        File.WriteAllText(Path.Combine(root, "group-windows.json"), JsonSerializer.Serialize(new { ProcessId = Environment.ProcessId, handles }));
    }

    internal static async Task RunHover(string root)
    {
        using var preview = new NativeTaskbarGroupPreview();
        GetCursorPos(out var original);
        var checks = new List<string>();
        string? failure = null;
        try
        {
            nint bar = FindWindowEx(0, 0, "Shell_TrayWnd", null);
            foreach (int count in new[] { 3, 1 })
            {
                if (count == 1)
                {
                    foreach (var window in Probes.Skip(1)) window.Close();
                    await Task.Delay(1500);
                }
                var contents = await Task.Run(() => NativeTaskbarContents.Measure(bar));
                string id = $"DesktopNook.GroupVerification.{Environment.ProcessId}";
                int index = contents.HasValue ? Array.IndexOf(contents.Value.AppIds, id) : -1;
                if (index < 0) throw new IOException("没有找到测试图标");
                preview.Update(bar, contents!.Value);
                var button = contents.Value.AppButtons[index];
                if (!SetCursorPos((int)(button.Left + button.Width / 2), (int)(button.Top + button.Height / 2)))
                    throw new IOException("测试指针不可用");
                preview.Update(bar, contents.Value);
                for (int n = 0; n < 45 && preview.Popup is null; n++) await Task.Delay(100);
                if (preview.Popup is null) throw new IOException("自然悬停未显示预览：" + preview.Diagnostic);
                if (Find<Button>(preview.Popup).Count() != count) throw new IOException("预览窗口数不匹配");
                checks.Add($"悬停显示 {count} 个窗口的实时预览");
                SetCursorPos((int)button.Left, (int)button.Top - 300);
                preview.Update(bar, contents.Value);
                await Task.Delay(600);
                if (preview.Popup is not null) throw new IOException("移出后未关闭");
                checks.Add("移出后关闭预览");
            }
        }
        catch (Exception error) { failure = error.ToString(); }
        finally { SetCursorPos(original.X, original.Y); }
        File.WriteAllText(Path.Combine(root, "hover-verification.json"), JsonSerializer.Serialize(new { passed = checks.Count, failure, checks }));
        Application.Current.Shutdown(failure is null ? 0 : 1);
    }

    internal static async Task Run(string root)
    {
        var checks = new List<string>(); string? failure = null;
        using var recovery = new NativeTaskbarGroupPreview();
        GetCursorPos(out var original);
        try
        {
            nint bar = FindWindowEx(0, 0, "Shell_TrayWnd", null);
            Check(bar != 0, "找到现有 Windows 任务栏");
            string id = $"DesktopNook.GroupVerification.{Environment.ProcessId}";
            var candidates = await Task.Run(() => NativeTaskbarGroupPreview.WindowsFor(id));
            Check(candidates.Count == 3 && candidates.All(item => Probes.Any(window => new WindowInteropHelper(window).Handle == item.Handle)),
                "分组只匹配三个隔离测试窗口");
            NativeTaskbarContents.Measurement? contents = null; int index = -1;
            for (int attempt = 0; attempt < 30 && index < 0; attempt++)
            {
                await Task.Delay(150);
                contents = await Task.Run(() => NativeTaskbarContents.Measure(bar));
                if (contents.HasValue) index = Array.IndexOf(contents.Value.AppIds, id);
            }
            Check(index >= 0, "Windows 将测试窗口归为同一任务栏分组");
            await Task.Delay(700);
            contents = await Task.Run(() => NativeTaskbarContents.Measure(bar));
            index = contents.HasValue ? Array.IndexOf(contents.Value.AppIds, id) : -1;
            Check(index >= 0, "胶囊完成伸缩后重新确认分组位置");
            recovery.Update(bar, contents!.Value);
            nint target = new WindowInteropHelper(Probes[1]).Handle;
            ShowWindowAsync(target, 6);
            await Task.Delay(200);
            Check(IsIconic(target), "目标窗口已最小化");
            var button = contents.Value.AppButtons[index];
            await Click(new Point(button.Left + button.Width / 2, button.Top + button.Height / 2));
            for (int wait = 0; wait < 45 && recovery.Popup is null; wait++) await Task.Delay(100);
            if (recovery.Popup is null) throw new Exception("窗口预览未出现：" + recovery.Diagnostic);
            Check(true, "真实鼠标点击分组图标后弹出窗口选择");
            var popup = recovery.Popup!;
            popup.UpdateLayout();
            var choices = Find<Button>(popup).ToList();
            Check(choices.Count == 3, "三个窗口各有独立可点击预览");
            Snapshot(popup, Path.Combine(root, "group-preview.png"));
            var choice = choices.Single(item => AutomationProperties.GetAutomationId(item) == "TaskbarWindow-" + target);
            var center = choice.PointToScreen(new Point(choice.ActualWidth / 2, choice.ActualHeight / 2));
            await Click(center);
            for (int wait = 0; wait < 30 && (GetForegroundWindow() != target || IsIconic(target)); wait++) await Task.Delay(100);
            Check(GetForegroundWindow() == target && !IsIconic(target), "真实鼠标点击缩略图后还原并激活对应窗口");
            Check(recovery.Popup is null, "选择窗口后释放预览");
            recovery.Dispose();
            Check(FindWindowEx(0, 0, "Shell_TrayWnd", null) == bar, "验收全程保留原 Explorer 任务栏");
        }
        catch (Exception error) { failure = error.ToString(); }
        finally
        {
            recovery.Dispose();
            SetCursorPos(original.X, original.Y);
            File.WriteAllText(Path.Combine(root, "group-preview-verification.json"), JsonSerializer.Serialize(new { success = failure is null, passed = checks.Count, checks, failure }, new JsonSerializerOptions { WriteIndented = true }));
            Application.Current.Shutdown(failure is null ? 0 : 1);
        }
        void Check(bool value, string text) { if (!value) throw new Exception(text); checks.Add(text); }
        static async Task Click(Point point, bool right = false)
        {
            if (!SetCursorPos((int)point.X, (int)point.Y)) throw new InvalidOperationException("无法定位测试鼠标。");
            mouse_event(right ? 8u : 2u, 0, 0, 0, 0); await Task.Delay(90); mouse_event(right ? 16u : 4u, 0, 0, 0, 0); await Task.Delay(100);
        }
    }
    internal static async Task RunContext(string root)
    {
        var checks = new List<string>(); string? failure = null; nint testMenu = 0;
        using var recovery = new NativeTaskbarGroupPreview();
        using var appearance = new ContextAppearanceVerification(root);
        GetCursorPos(out var original);
        try
        {
            nint bar = FindWindowEx(0, 0, "Shell_TrayWnd", null);
            Check(bar != 0 && GetWindowRect(bar, out _), "读取现有任务栏，不改变任务栏模式");
            string id = $"DesktopNook.GroupVerification.{Environment.ProcessId}";
            NativeTaskbarContents.Measurement? contents = null; int index = -1;
            for (int wait = 0; wait < 30 && index < 0; wait++)
            {
                await Task.Delay(120); contents = await Task.Run(() => NativeTaskbarContents.Measure(bar));
                if (contents.HasValue) index = Array.IndexOf(contents.Value.AppIds, id);
            }
            Check(index >= 0, "识别独立沙箱进程的软件图标");
            await Task.Delay(700); contents = await Task.Run(() => NativeTaskbarContents.Measure(bar));
            index = contents.HasValue ? Array.IndexOf(contents.Value.AppIds, id) : -1;
            Check(index >= 0, "在胶囊稳定后读取物理图标坐标");
            Rect prior = Rect.Empty; int stable = 0;
            for (int wait = 0; wait < 16 && stable < 3; wait++)
            {
                await Task.Delay(250); contents = await Task.Run(() => NativeTaskbarContents.Measure(bar));
                index = contents.HasValue ? Array.IndexOf(contents.Value.AppIds, id) : -1;
                if (index < 0) continue;
                Rect current = contents!.Value.AppButtons[index];
                stable = current == prior ? stable + 1 : 0; prior = current;
            }
            if (index < 0 || stable < 3) throw new Exception("Test taskbar icon did not settle before input");
            var button = contents!.Value.AppButtons[index];
            recovery.Update(bar, contents.Value with { AppButtons = [button], AppIds = [id] });
            Probes[0].Activate();
            if (GetWindowRect(new WindowInteropHelper(Probes[0]).Handle, out var focusBounds))
            {
                SetCursorPos(focusBounds.Left + 80, focusBounds.Top + 60);
                mouse_event(2, 0, 0, 0, 0); await Task.Delay(70); mouse_event(4, 0, 0, 0, 0);
                await Task.Delay(150);
            }
            SetForegroundWindow(bar);
            await Task.Delay(150);
            SetCursorPos((int)(button.Left + button.Width / 2), (int)(button.Top + button.Height / 2));
            await SendRight(button);
            for (int wait = 0; wait < 35 && !recovery.ContextMenus.Aligned; wait++) await Task.Delay(100);
            nint menu = recovery.ContextMenus.LastMenu;
            testMenu = menu;
            if (menu == 0 || !recovery.ContextMenus.Aligned) throw new Exception(recovery.ContextMenus.Diagnostic + "; mouse=" + recovery.Diagnostic + "; button=" + button);
            Check(true, "真实鼠标右键触发系统菜单并完成定位");
            Check(GetWindowRect(menu, out var bounds) && Math.Abs((bounds.Left + bounds.Right) / 2d -
                (button.Left + button.Width / 2)) <= 3 && bounds.Bottom <= button.Top, "菜单位于所点图标正上方并保持原尺寸");
            var items = await Task.Run(() => AutomationElement.FromHandle(menu).FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "SystemItemList"))?.Current.BoundingRectangle);
            Check(items is { } r && r.Left >= bounds.Left && r.Right <= bounds.Right && r.Top >= bounds.Top && r.Bottom <= bounds.Bottom,
                "原生菜单内容坐标与窗口位置一致");
            File.WriteAllText(Path.Combine(root, "context-placement.json"), JsonSerializer.Serialize(new {
                icon = new { button.Left, button.Top, button.Width, button.Height },
                menu = new { bounds.Left, bounds.Top, bounds.Right, bounds.Bottom },
                centerDifference = Math.Abs((bounds.Left + bounds.Right) / 2d - (button.Left + button.Width / 2))
            }, new JsonSerializerOptions { WriteIndented = true }));
            SnapshotNative(menu, Path.Combine(root, "taskbar-context-menu.png"));
            if (GetForegroundWindow() == menu) { keybd_event(27, 1, 0, 0); keybd_event(27, 1, 2, 0); }
            for (int wait = 0; wait < 15 && IsWindowVisible(menu) && GetForegroundWindow() == menu; wait++) await Task.Delay(80);
            Check(!IsWindowVisible(menu) || GetForegroundWindow() != menu, "Esc 关闭原生右键菜单");
            recovery.Dispose();
            int cloaked = 0;
            for (int wait = 0; wait < 30; wait++)
            {
                DwmGetWindowAttribute(menu, 14, out cloaked, 4);
                if (cloaked != 0) break;
                await Task.Delay(30);
            }
            Check(cloaked != 0, "首帧专项仅在系统菜单隐藏后改变旧位置");
            await Task.Delay(2200); // Let any separately installed old-version observer expire.
            SetWindowPos(menu, 0, 20, bounds.Top, 0, 0, 0x4215); await Task.Delay(60);
            using var firstRequest = new NativeTaskbarGroupPreview();
            firstRequest.Update(bar, contents.Value with { AppButtons = [button], AppIds = [id] });
            double firstRequestAt = appearance.Now;
            SetForegroundWindow(bar); await SendRight(button);
            for (int wait = 0; wait < 35 && !firstRequest.ContextMenus.Aligned; wait++) await Task.Delay(100);
            Check(appearance.MisplacedWhileHidden(menu, firstRequestAt, 20),
                "系统菜单重新激活时实际应用了故意放错的隐藏坐标，故障注入有效");
            Check(firstRequest.ContextMenus.Aligned && appearance.FirstUncloakedAligned(menu, firstRequestAt, button),
                "新会话首次右键在系统菜单解除隐藏前已完成定位，未显示故意放错的旧坐标");
            if (GetForegroundWindow() == menu) { keybd_event(27, 1, 0, 0); keybd_event(27, 1, 2, 0); }
            Check(FindWindowEx(0, 0, "Shell_TrayWnd", null) == bar, "验收未重启或替换 Explorer 任务栏");
        }
        catch (Exception error) { failure = error.ToString(); }
        finally
        {
            if (testMenu != 0 && GetForegroundWindow() == testMenu)
            { keybd_event(27, 1, 0, 0); keybd_event(27, 1, 2, 0); await Task.Delay(80); }
            recovery.Dispose(); SetCursorPos(original.X, original.Y);
            File.WriteAllText(Path.Combine(root, "context-verification.json"), JsonSerializer.Serialize(new { success = failure is null,
                passed = checks.Count, checks, failure }, new JsonSerializerOptions { WriteIndented = true }));
            Application.Current.Shutdown(failure is null ? 0 : 1);
        }
        void Check(bool value, string name) { if (!value) throw new Exception(name); checks.Add(name); }
    }

    private static IEnumerable<T> Find<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T target) yield return target;
            foreach (var nested in Find<T>(child)) yield return nested;
        }
    }
    internal static void Snapshot(Window window, string path)
    {
        SnapshotNative(new WindowInteropHelper(window).Handle, path);
    }
    internal static void SnapshotNative(nint handle, string path)
    {
        // Capture the compositor, including DWM thumbnails and immersive menus.
        if (!GetWindowRect(handle, out var bounds)) throw new IOException("无法读取截图窗口。");
        int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
        nint screen = GetDC(0), memory = CreateCompatibleDC(screen), bitmap = CreateCompatibleBitmap(screen, width, height);
        nint previous = SelectObject(memory, bitmap);
        try
        {
            BitBlt(memory, 0, 0, width, height, screen, bounds.Left, bounds.Top, 0x40CC0020);
            var source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(source));
            using var file = File.Create(path); encoder.Save(file);
        }
        finally { SelectObject(memory, previous); DeleteObject(bitmap); DeleteDC(memory); ReleaseDC(0, screen); }
    }
    internal static void PlaceBehind(Window window, Window foreground) => SetWindowPos(new WindowInteropHelper(window).Handle,
        new WindowInteropHelper(foreground).Handle, 0, 0, 0, 0, 0x13);
    private static async Task SendRight(Rect button)
    {
        int x = (int)(button.Left + button.Width / 2), y = (int)(button.Top + button.Height / 2);
        int vx = GetSystemMetrics(76), vy = GetSystemMetrics(77), vw = GetSystemMetrics(78), vh = GetSystemMetrics(79);
        int absoluteX = (int)Math.Round((x - vx) * 65535d / Math.Max(1, vw - 1));
        int absoluteY = (int)Math.Round((y - vy) * 65535d / Math.Max(1, vh - 1));
        var inputs = new[] { new TestInput { Mouse = new() { X = absoluteX, Y = absoluteY, Flags = 0xc009 } },
            new TestInput { Mouse = new() { X = absoluteX, Y = absoluteY, Flags = 0xc011 } } };
        SetCursorPos(x, y); await Task.Delay(160);
        if (SendInput(1, [inputs[0]], Marshal.SizeOf<TestInput>()) != 1) throw new Exception("Native test input was not accepted");
        await Task.Delay(70);
        if (SendInput(1, [inputs[1]], Marshal.SizeOf<TestInput>()) != 1) throw new Exception("Native test input was not accepted");
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct TestMouse { public int X, Y; public uint Data, Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct TestInput { public uint Type; public TestMouse Mouse; }
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, TestInput[] input, int size);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint handle, int attribute, out int value, int size);
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindowEx(nint parent, nint after, string name, string? title);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint x, uint y, uint data, nuint extra);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out NativeRect rect);
    [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, nuint extra);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint value);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint value);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(nint target, int x, int y, int width, int height, nint source, int sx, int sy, uint flags);
}
