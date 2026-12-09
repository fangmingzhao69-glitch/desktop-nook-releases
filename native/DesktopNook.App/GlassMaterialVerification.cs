using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DesktopNook.App;

internal static class GlassMaterialVerification
{
    internal static FrameworkElement ReferenceBackdrop()
    {
        var scene = new Canvas { Width = 1280, Height = 840,
            Background = new LinearGradientBrush(new GradientStopCollection { new(Color.FromRgb(178,201,226),0),
                new(Color.FromRgb(224,211,218),.5), new(Color.FromRgb(224,173,153),1) }, new Point(0,0),new Point(1,1)) };
        scene.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M0,440 C270,90 340,590 650,380 C940,130 1140,340 1280,190 L1280,840 H0 Z"),
            Fill = new SolidColorBrush(Color.FromArgb(135,87,125,158)) });
        scene.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M0,670 C300,320 530,770 790,530 C1070,320 1160,640 1280,400 L1280,840 H0 Z"),
            Fill = new SolidColorBrush(Color.FromArgb(125,79,115,116)) });
        return new Viewbox { Stretch = Stretch.Fill, Child = scene };
    }

    internal static async Task CheckSurface(MainWindow main, Window board, string root, Action<bool,string> check)
    {
        main.FinishPanelMotion(); main.KeepOpenForVerification = true;
        board.Content = new Border { Background = new LinearGradientBrush(Colors.SlateBlue, Colors.DarkSalmon, 35) };
        GroupPreviewVerification.PlaceBehind(board, main); main.Activate();
        for (int i = 0; i < 25 && main.GlassMaterial?.HasFrame != true; i++) await Task.Delay(100);
        check(main.GlassMaterial is { HasFrame: true, Running: true }, "连续玻璃使用实际后方背景，独立于前景内容绘制");
        check(main.GlassBackdropImage.Source is BitmapSource soft && soft.PixelWidth < main.ActualWidth &&
            main.GlassBackdropImage.Effect is null, "玻璃背景使用较小的预柔化位图，避免全尺寸模糊中间表面");
        board.Content = new Border { Background = Brushes.CadetBlue };
        await Task.Delay(1300);
        int before = main.GlassMaterial!.UpdatedFrames;
        var backingBitmap = main.GlassBackdropImage.Source;
        board.Content = new Border { Background = Brushes.SandyBrown };
        for (int i = 0; i < 20 && main.GlassMaterial.UpdatedFrames == before; i++) await Task.Delay(100);
        check(main.GlassMaterial.UpdatedFrames > before, "后方背景改变时玻璃材质会更新");
        check(ReferenceEquals(backingBitmap, main.GlassBackdropImage.Source), "背景变化原地更新同一位图，避免持续创建原生图片资源");
        await Task.Delay(1000);
        before = main.GlassMaterial.UpdatedFrames;
        main.SetStatus("独立沙箱：前景变化不进入背景采样");
        await Task.Delay(1000);
        check(main.GlassMaterial.UpdatedFrames == before, "前景自身被排除，状态文字更新不造成背景反馈");
        check(GetWindowDisplayAffinity(new WindowInteropHelper(main).Handle, out uint affinity) && affinity == 0,
            "普通截图和屏幕共享继续包含折页窗口");
        main.TogglePanel(); await Task.Delay(700);
        check(main.WindowState == WindowState.Minimized && main.GlassMaterial is { Running: false, BufferBytes: 0, CaptureSuspended: true } &&
            main.GlassBackdropImage.Source is null, "收起时停止采样并释放持有的背景缓冲");
        main.ShowPanel(); await Task.Delay(800); main.FinishPanelMotion();
        check(main.GlassMaterial is { HasFrame: true, Running: true }, "重新展开时恢复玻璃背景");
        ThemePalette.Apply(ThemePalette.Mode, "grape");
        check(main.GlassMaterial is { Running: false, BufferBytes: 0, CaptureSuspended: true }, "切换其他主题时停止采样并清空背景像素");
        ThemePalette.Apply(ThemePalette.Mode, "glass");
        await Task.Delay(900);
        check(main.GlassMaterial is { HasFrame: true, CaptureInstances: 1 }, "重新展开及切回玻璃主题复用同一原生采集器");
        main.GlassMaterial!.ResetDisplay(); await Task.Delay(1000);
        check(main.GlassMaterial is { HasFrame: true, CaptureInstances: 1 }, "显示区域刷新保留原生采集器并恢复有效背景");
        main.IsHitTestVisible = false;
        main.GlassMaterial.EnterFallbackForVerification();
        main.GlassMaterial.RefreshVisibility();
        await Task.Delay(350);
        check(main.GlassMaterial is { Running: false, HasFrame: false, BufferBytes: 0, CaptureInstances: 1 },
            "玻璃回退后停止定时采集，释放缓冲并保持采集器实例");
        main.GlassMaterial.ResetDisplay();
        await Task.Delay(900);
        check(main.GlassMaterial is { Running: true, HasFrame: true, CaptureInstances: 1 },
            "显示变化使回退材质恢复采样");
        board.Content = ReferenceBackdrop(); await Task.Delay(1100);
        GroupPreviewVerification.Snapshot(main, Path.Combine(root, "glass-material-final.png"));
        foreach (string mode in new[] { "light", "dark" })
        {
            ThemePalette.Apply(mode, "glass");
            await Task.Delay(1100);
            var tint = ((SolidColorBrush)main.GlassBackdropTint.Fill).Color;
            check(tint.A <= 112, mode + " 玻璃主体保留超过一半的背景色透出");
            foreach (string key in new[] { "NoteSurfaceBrush" })
            {
                var local = ((SolidColorBrush)main.Resources[key]).Color;
                double alpha = 1 - (1 - tint.A / 255d) * (1 - local.A / 255d);
                byte channel = mode == "dark" ? (byte)255 : (byte)0;
                var background = Color.FromRgb((byte)(tint.R * alpha + channel * (1 - alpha)),
                    (byte)(tint.G * alpha + channel * (1 - alpha)), (byte)(tint.B * alpha + channel * (1 - alpha)));
                double Luminance(Color color)
                {
                    double Linear(byte value) => value / 255d <= .04045 ? value / 255d / 12.92 : Math.Pow((value / 255d + .055) / 1.055, 2.4);
                    return .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
                }
                double ink = Luminance(ThemePalette.Brush("TextSecondaryBrush").Color), surface = Luminance(background);
                check((Math.Max(ink, surface) + .05) / (Math.Min(ink, surface) + .05) >= 4.5,
                    mode + " / " + key + " 在黑白极端背景上仍保留阅读对比度");
            }
            GroupPreviewVerification.Snapshot(main, Path.Combine(root, "clear-material-" + mode + ".png"));
        }
        var scene = new Grid() { Background = Brushes.WhiteSmoke };
        scene.ColumnDefinitions.Add(new ColumnDefinition());
        scene.ColumnDefinitions.Add(new ColumnDefinition());
        var darkPane = new Border { Background = Brushes.DarkSlateGray };
        Grid.SetColumn(darkPane, 1);
        scene.Children.Add(darkPane);
        scene.Children.Add(new TextBlock { Text = "窗口背景\n模拟文字与边界", Margin = new Thickness(100), FontSize = 48, Foreground = Brushes.Black });
        board.Content = scene;
        await Task.Delay(1100);
        GroupPreviewVerification.Snapshot(main, Path.Combine(root, "clear-material-busy-dark.png"));
        main.IsHitTestVisible = true;

        // Identical input with and without the rim: background geometry should
        // change near the perimeter while the middle and bitmap identity stay put.
        const int side = 90;
        var pixels = new byte[side * side * 4];
        for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                int offset = (y * side + x) * 4;
                pixels[offset] = pixels[offset + 1] = pixels[offset + 2] = (byte)(y * 2);
                pixels[offset + 3] = 255;
            }
        var frame = new GlassBackdropFrame();
        var plain = frame.Create(pixels, side, side, side * 4, 8);
        var plainPixels = new byte[30 * 30 * 4];
        plain.CopyPixels(plainPixels, 30 * 4, 0);
        var rim = frame.Create(pixels, side, side, side * 4, 8, new(0, 0, side, side, 1));
        var rimPixels = new byte[plainPixels.Length];
        rim.CopyPixels(rimPixels, 30 * 4, 0);
        check(ReferenceEquals(plain, rim) && plainPixels[15 * 4] != rimPixels[15 * 4] &&
            plainPixels[(15 * 30 + 15) * 4] == rimPixels[(15 * 30 + 15) * 4],
            "边缘折射改变周边背景且保持中心与位图复用");
    }
    internal static async Task RunCapture(string root)
    {
        Directory.CreateDirectory(root);
        string? failure = null;
        using var capture = new GlassBackdropCapture();
        var board = new Window { Width = 520, Height = 340, Left = 100, Top = 100, WindowStyle = WindowStyle.None,
            ShowInTaskbar = false, Topmost = true, Background = new SolidColorBrush(Color.FromRgb(35, 140, 215)) };
        var cover = new Window { Width = 400, Height = 240, Left = 150, Top = 150, WindowStyle = WindowStyle.None,
            ShowInTaskbar = false, Topmost = true, Background = Brushes.Red };
        try
        {
            board.Show(); cover.Show(); cover.Activate(); await Task.Delay(250);
            var rect = new GlassBackdropCapture.NativeRect { Left = 170, Top = 170, Right = 530, Bottom = 350 };
            var image = capture.Capture(rect, [new WindowInteropHelper(cover).Handle]) ?? throw new Exception(capture.Status);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
            using (var file = File.Create(Path.Combine(root, "filtered-background.png"))) encoder.Save(file);
            GroupPreviewVerification.Snapshot(board, Path.Combine(root, "visible-test-board.png"));
            var unfiltered = capture.Capture(rect, []);
            if (unfiltered is not null)
            {
                var second = new PngBitmapEncoder(); second.Frames.Add(BitmapFrame.Create(unfiltered));
                using var secondFile = File.Create(Path.Combine(root, "unfiltered-background.png")); second.Save(secondFile);
            }
            var pixel = new byte[4]; image.CopyPixels(new Int32Rect(100, 70, 1, 1), pixel, 4, 0);
            if (Math.Abs(pixel[0] - 215) > 4 || Math.Abs(pixel[1] - 140) > 4 || Math.Abs(pixel[2] - 35) > 4)
                throw new Exception("过滤或颜色通道不正确：" + string.Join(',', pixel));
            var softened = capture.Capture(rect, [new WindowInteropHelper(cover).Handle], 22) ?? throw new Exception("No softened capture");
            if (softened.PixelWidth != 120 || softened.PixelHeight != 60) throw new Exception("Background resolution was not reduced");
            softened.CopyPixels(new Int32Rect(60, 30, 1, 1), pixel, 4, 0);
            if (Math.Abs(pixel[0] - 215) > 4 || Math.Abs(pixel[1] - 140) > 4 || Math.Abs(pixel[2] - 35) > 4)
                throw new Exception("Pre-softening changed a constant color or its channel order");
            if (!ReferenceEquals(softened, capture.Capture(rect, [new WindowInteropHelper(cover).Handle], 22)))
                throw new Exception("Unchanged softened frame was not reused");
            capture.Suspend();
            if (capture.BufferBytes != 0) throw new Exception("Softening buffers survived suspension");
        }
        catch (Exception error) { failure = error.ToString(); }
        finally
        {
            cover.Close(); board.Close();
            File.WriteAllText(Path.Combine(root, "glass-capture-verification.json"), JsonSerializer.Serialize(new { success = failure is null,
                capture.Status, capture.Format, failure }, new JsonSerializerOptions { WriteIndented = true }));
            Application.Current.Shutdown(failure is null ? 0 : 1);
        }
    }
    [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(nint window, out uint affinity);
}
