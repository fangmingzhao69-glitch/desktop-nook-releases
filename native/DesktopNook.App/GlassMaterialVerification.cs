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
        main.FinishPanelMotion();
        main.KeepOpenForVerification = true;
        ThemePalette.Apply("dark", "glass");
        var scene = new Canvas
        {
            Background = new LinearGradientBrush(Color.FromRgb(30, 60, 91), Color.FromRgb(22, 54, 70), 60),
            UseLayoutRounding = true,
            SnapsToDevicePixels = true
        };
        board.Content = scene;
        GroupPreviewVerification.PlaceBehind(board, main);
        main.Activate();
        board.UpdateLayout();

        var start = main.PointToScreen(new Point(main.ActualWidth * .09, main.ActualHeight * .65));
        var patch = new ScreenPoint((int)Math.Round(start.X), (int)Math.Round(start.Y));
        var corner = board.PointFromScreen(new Point(patch.X, patch.Y));
        var dpi = VisualTreeHelper.GetDpi(board);
        var caption = new TextBlock
        {
            Text = "后方窗口",
            Foreground = Brushes.White,
            FontSize = 22,
            FontWeight = FontWeights.SemiBold
        };
        Canvas.SetLeft(caption, corner.X);
        Canvas.SetTop(caption, corner.Y - 83);
        scene.Children.Add(caption);
        var legend = new TextBlock
        {
            Text = "细线间隔 1 像素  ·  小字 11 DIP",
            Foreground = Brushes.LightCyan,
            FontSize = 11
        };
        Canvas.SetLeft(legend, corner.X);
        Canvas.SetTop(legend, corner.Y - 48);
        scene.Children.Add(legend);

        var lines = new System.Windows.Shapes.Rectangle[120];
        for (int index = 0; index < lines.Length; index++)
        {
            var line = new System.Windows.Shapes.Rectangle
            {
                Width = 1 / dpi.DpiScaleX,
                Height = 28,
                Fill = index % 2 == 0 ? Brushes.LightCyan : Brushes.MidnightBlue
            };
            Canvas.SetLeft(line, corner.X + index / dpi.DpiScaleX);
            Canvas.SetTop(line, corner.Y);
            scene.Children.Add(line);
            lines[index] = line;
        }

        main.Opacity = 0;
        await Task.Delay(250);
        var bare = ScreenPixels(patch with { Y = patch.Y + 8 }, 12);
        GroupPreviewVerification.Snapshot(main, Path.Combine(root, "detail-uncovered.png"));
        main.Opacity = 1;
        await Task.Delay(250);
        var throughGlass = ScreenPixels(patch with { Y = patch.Y + 8 }, bare.Length);
        check(bare.Zip(bare.Skip(1), PixelDistance).All(delta => delta >= 100),
            "校验背景含有相邻高反差的一像素细线");
        var panelTint = ((SolidColorBrush)main.Surface.Background).Color;
        check(bare.Select(pixel => BlendPixel(pixel, panelTint)).Zip(throughGlass, PixelDistance).All(delta => delta <= 4) &&
            throughGlass.Zip(throughGlass.Skip(1), PixelDistance).All(delta => delta >= 60),
            "逐像素校验背景透色，保留一像素细线的清晰边界");
        GroupPreviewVerification.Snapshot(main, Path.Combine(root, "detail-through-glass.png"));

        nint handle = new WindowInteropHelper(main).Handle;
        var empty = main.PointToScreen(new Point(main.ActualWidth * .42, main.ActualHeight * .72));
        check(WindowFromPoint(new((int)empty.X, (int)empty.Y)) == handle,
            "透明留白继续接收折页的鼠标输入");
        check(GetWindowDisplayAffinity(handle, out uint affinity) && affinity == 0,
            "普通截图和屏幕共享继续包含折页窗口");

        lines[0].Fill = Brushes.Gold;
        await Task.Delay(250);
        var changed = ScreenPixels(patch with { Y = patch.Y + 8 }, 1)[0];
        check(PixelDistance(throughGlass[0], changed) > 60 &&
            PixelDistance(BlendPixel(0x00d7ff, panelTint), changed) <= 4, "后方窗口颜色变化直接透过玻璃");
        main.TogglePanel();
        await Task.Delay(700);
        check(main.WindowState == WindowState.Minimized, "直透主题可正常收起");
        main.ShowPanel();
        await Task.Delay(800);
        main.FinishPanelMotion();
        check(main.WindowState == WindowState.Normal &&
            PixelDistance(throughGlass[1], ScreenPixels(patch with { Y = patch.Y + 8 }, 2)[1]) <= 8,
            "展开后保留原生透明与背景细节");

        ThemePalette.Apply("dark", "grape");
        check(main.Surface.Background is SolidColorBrush { Color.A: 255 }, "切换回纸页主题使用实色");
        board.Content = ReferenceBackdrop();
        foreach (string mode in new[] { "light", "dark" })
        {
            ThemePalette.Apply(mode, "glass");
            await Task.Delay(250);
            check(main.TitleSurface.Background is SolidColorBrush { Color.A: >= 100 and <= 145 } &&
                ReferenceEquals(main.TitleSurface.Background, main.GlassFooterSurface.Background) &&
                ReferenceEquals(main.TitleSurface.BorderBrush, main.GlassFooterSurface.BorderBrush),
                mode + " 顶栏和底栏共用透明底色及分隔线");
            check(main.Summary.FontWeight == FontWeights.SemiBold && main.Summary.Effect is not null &&
                ReferenceEquals(main.Summary.Effect, main.BrandSubtitle.Effect),
                mode + " 小字采用半粗字重，顶栏和底栏共享局部字边效果");
            var tint = ((SolidColorBrush)main.Surface.Background).Color;
            check(tint.A is > 0 and <= 168, mode + " 晴空玻璃主体保留至少三分之一的背景透色");
            var bar = ((SolidColorBrush)main.TitleSurface.Background).Color;
            double barTransmission = (1 - tint.A / 255d) * (1 - bar.A / 255d);
            check(barTransmission is >= .15 and <= .22, mode + " 顶栏和底栏透色控制在 15% 至 22%");
            var local = ((SolidColorBrush)main.Resources["NoteSurfaceBrush"]).Color;
            double tintAlpha = tint.A / 255d, localAlpha = local.A / 255d;
            byte wallpaper = mode == "dark" ? (byte)255 : (byte)0;
            byte Extreme(byte channel) => (byte)Math.Round(channel * tintAlpha + wallpaper * (1 - tintAlpha));
            double baseLight = Luminance(Color.FromRgb(Extreme(tint.R), Extreme(tint.G), Extreme(tint.B)));
            foreach (string key in new[] { "TextPrimaryBrush", "TextSecondaryBrush" })
            {
                double text = Luminance(ThemePalette.Brush(key).Color);
                check((Math.Max(text, baseLight) + .05) / (Math.Min(text, baseLight) + .05) >= 4.5,
                    mode + " " + key + " 在最不利背景上与面板底色的对比度至少为 4.5:1");
            }
            byte Composite(byte panel, byte card) => (byte)Math.Round(
                card * localAlpha + (panel * tintAlpha + wallpaper * (1 - tintAlpha)) * (1 - localAlpha));
            var background = Color.FromRgb(Composite(tint.R, local.R), Composite(tint.G, local.G), Composite(tint.B, local.B));
            double ink = Luminance(ThemePalette.Brush("TextSecondaryBrush").Color), surface = Luminance(background);
            check((Math.Max(ink, surface) + .05) / (Math.Min(ink, surface) + .05) >= 4.5,
                mode + " 便签在黑白极端背景上仍保留阅读对比度");
            GroupPreviewVerification.Snapshot(main, Path.Combine(root, "clear-material-" + mode + ".png"));
        }

        var page = new Grid();
        page.ColumnDefinitions.Add(new ColumnDefinition());
        page.ColumnDefinitions.Add(new ColumnDefinition());
        for (int column = 0; column < 2; column++)
        {
            var paragraph = new TextBlock
            {
                Text = string.Join("\n", Enumerable.Repeat("项目进度    设计方案    会议记录    12 月工作安排    阅读清单    待办事项", 48)),
                Background = column == 0 ? Brushes.White : Brushes.Black,
                Foreground = column == 0 ? Brushes.Black : Brushes.White,
                FontSize = 14, LineHeight = 23, Padding = new Thickness(14)
            };
            Grid.SetColumn(paragraph, column);
            page.Children.Add(paragraph);
        }
        board.Content = page;
        foreach (var mode in new[] { "dark", "light" })
        {
            ThemePalette.Apply(mode, "glass");
            await Task.Delay(350);
            GroupPreviewVerification.Snapshot(main, Path.Combine(root, "reading-" + mode + ".png"));
        }
    }

    private static uint BlendPixel(uint original, Color tint)
    {
        uint Channel(int shift, byte color) => (uint)Math.Round(
            (((original >> shift) & 255) * (255 - tint.A) + color * tint.A) / 255d);
        return Channel(0, tint.R) | Channel(8, tint.G) << 8 | Channel(16, tint.B) << 16;
    }

    private static double Luminance(Color color)
    {
        static double Linear(byte value) => value / 255d <= .04045 ? value / 255d / 12.92 : Math.Pow((value / 255d + .055) / 1.055, 2.4);
        return .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
    }

    private static int PixelDistance(uint first, uint second)
    {
        int blue = Math.Abs((int)(first >> 16 & 255) - (int)(second >> 16 & 255));
        int green = Math.Abs((int)(first >> 8 & 255) - (int)(second >> 8 & 255));
        int red = Math.Abs((int)(first & 255) - (int)(second & 255));
        return Math.Max(blue, Math.Max(green, red));
    }

    private static uint[] ScreenPixels(ScreenPoint origin, int count)
    {
        nint screen = GetDC(0);
        if (screen == 0) throw new IOException("无法读取验证屏幕");
        try
        {
            var pixels = new uint[count];
            for (int index = 0; index < pixels.Length; index++)
            {
                pixels[index] = GetPixel(screen, origin.X + index, origin.Y);
                if (pixels[index] == uint.MaxValue) throw new IOException("无法读取验证像素");
            }
            return pixels;
        }
        finally { ReleaseDC(0, screen); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct ScreenPoint(int X, int Y);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint context);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(nint context, int x, int y);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(ScreenPoint point);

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
