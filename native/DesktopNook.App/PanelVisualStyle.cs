using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace DesktopNook.App;

internal static class PanelVisualStyle
{
    internal static readonly (string Id, string Name)[] Choices = [("paper", "经典纸页"), ("mist", "柔雾纸页"), ("glass", "通透玻璃"), ("crystal", "晶透玻璃")];
    internal static string Selected { get; private set; } = "paper";
    internal static void Select(string style)
    {
        Selected = Choices.Any(choice => choice.Id == style) ? style : "paper";
        if (Application.Current.MainWindow is MainWindow main) Apply(main);
    }
    internal static void Apply(MainWindow main)
    {
        bool glassTheme = ThemePalette.Family.IsGlass && !SystemParameters.HighContrast;
        bool paper = (!glassTheme && Selected == "paper") || SystemParameters.HighContrast;
        bool glass = (Selected is "glass" or "crystal" || glassTheme) && !SystemParameters.HighContrast;
        bool crystal = (Selected == "crystal" || glassTheme) && !SystemParameters.HighContrast;
        var canvas = ThemePalette.Brush("CanvasBrush").Color;
        var title = ThemePalette.Brush("FoldTitleBrush").Color;
        // An accent on a per-pixel WPF window becomes opaque on current builds.
        // Clear that accent for crystal glass and keep the real alpha surface.
        bool materialReady = SetBlur(new WindowInteropHelper(main).Handle, !paper && !crystal, glass);
        if (crystal) materialReady = true;
        // Preserve 4.5:1 contrast for small labels even over the opposite
        // extreme of the desktop, with the remaining light transmitted directly.
        byte surfaceAlpha = crystal ? (byte)150 : glass ? (byte)170 : (byte)226;
        var panelColor = glassTheme
            ? ThemePalette.IsDark ? Color.FromArgb(160, 7, 21, 33) : Color.FromArgb(158, 250, 253, 255)
            : Color.FromArgb(!paper && materialReady ? surfaceAlpha : (byte)255, canvas.R, canvas.G, canvas.B);
        byte titleAlpha = glass && materialReady ? (byte)130 : (byte)255;
        var titleBrush = glassTheme
            ? new SolidColorBrush(Color.FromArgb(124, panelColor.R, panelColor.G, panelColor.B))
            : new SolidColorBrush(Color.FromArgb(titleAlpha, title.R, title.G, title.B));
        titleBrush.Freeze();
        main.ApplyPanelSurface(new SolidColorBrush(panelColor),
            titleBrush, paper ? 1 : glass ? 0 : .32,
            paper ? 1 : glass ? 0 : .38);
        main.ApplyGlassDetails(crystal && materialReady);
        main.PanelMotion.InvalidateSnapshot();
    }
    [StructLayout(LayoutKind.Sequential)] private struct Accent { public int State, Flags, Color, Animation; }
    [StructLayout(LayoutKind.Sequential)] private struct Composition { public int Attribute; public nint Data; public int Size; }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowCompositionAttribute(nint hwnd, ref Composition data);
    private static bool SetBlur(nint hwnd, bool enabled, bool glass)
    {
        if (hwnd == 0) return false;
        var accent = new Accent { State = enabled ? 3 : 0, Flags = 2, Color = glass ? 0x12FFFFFF : 0x32FFFFFF };
        nint memory = Marshal.AllocHGlobal(Marshal.SizeOf<Accent>());
        try
        {
            Marshal.StructureToPtr(accent, memory, false);
            var data = new Composition { Attribute = 19, Data = memory, Size = Marshal.SizeOf<Accent>() };
            return SetWindowCompositionAttribute(hwnd, ref data);
        }
        catch (EntryPointNotFoundException) { return false; }
        finally { Marshal.FreeHGlobal(memory); }
    }
}

public partial class MainWindow
{
    internal void ApplyGlassDetails(bool enabled)
    {
        GlassSheen.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        bool clearGlass = enabled && ThemePalette.Family.IsGlass;
        GlassSheen.Background = clearGlass ? Brushes.Transparent : (Brush)FindResource("CrystalGlassSheenBrush");
        GlassSheen.BorderThickness = clearGlass ? new Thickness(1.5) : new Thickness(0);
        GlassSheen.BorderBrush = clearGlass ? GlassCornerHighlights : Brushes.Transparent;
        Surface.BorderBrush = clearGlass
            ? new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(255, 248, 255, 255), 0),
                new(Color.FromArgb(224, 222, 250, 255), .18),
                new(Color.FromArgb(170, 173, 223, 246), .46),
                new(Color.FromArgb(199, 201, 239, 252), .71),
                new(Color.FromArgb(251, 241, 254, 255), 1)
            }, new Point(0, 0), new Point(1, .68))
            : enabled ? new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)) : ThemePalette.Brush("FoldEdgeBrush");
        Brush Tint(string key, byte alpha)
        {
            var color = ThemePalette.Brush(key).Color;
            var brush = new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
            brush.Freeze();
            return brush;
        }
        bool dark = ThemePalette.IsDark;
        Resources["GlassFooterBrush"] = clearGlass ? TitleSurface.Background : Brushes.Transparent;
        var barLine = clearGlass ? Tint("SurfaceBrush", dark ? (byte)48 : (byte)80) : Brushes.Transparent;
        Resources["GlassFooterLineBrush"] = barLine;
        Resources["PanelLabelWeight"] = clearGlass ? FontWeights.SemiBold : FontWeights.Normal;
        if (clearGlass)
        {
            TitleSurface.BorderBrush = barLine;
            var labelEdge = new DropShadowEffect
            {
                Color = dark ? Color.FromRgb(6, 19, 33) : Color.FromRgb(239, 250, 255),
                BlurRadius = 3,
                ShadowDepth = 0,
                Opacity = 1,
                RenderingBias = RenderingBias.Performance
            };
            labelEdge.Freeze();
            Resources["GlassLabelEdge"] = labelEdge;
        }
        else
        {
            TitleSurface.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "LineBrush");
            Resources.Remove("GlassLabelEdge");
        }

        Resources["NoteSurfaceBrush"] = clearGlass
            ? dark ? new SolidColorBrush(Color.FromArgb(210, 12, 29, 46)) : Tint("CanvasBrush", 215)
            : enabled ? Tint("SurfaceBrush", 210) : ThemePalette.Brush("SurfaceBrush");
        Resources["NoteBorderBrush"] = clearGlass
            ? new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(164, 233, 253, 255), 0),
                new(Color.FromArgb(65, 175, 223, 244), .53),
                new(Color.FromArgb(159, 213, 249, 255), 1)
            }, new Point(0, 0), new Point(.9, .65))
            : ThemePalette.Brush("LineBrush");
        Resources["NoteAccentThickness"] = clearGlass ? new Thickness(0) : new Thickness(3,0,0,0);
        Resources["NoteMetaBrush"] = clearGlass ? Tint("SurfaceBrush", 25) : ThemePalette.Brush("SurfaceSubtleBrush");
        if (clearGlass)
        {
            var color = ThemePalette.Brush("CanvasBrush").Color;
            const byte alpha = 117;
            var fade = new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(alpha, color.R, color.G, color.B), 0),
                new(Color.FromArgb(alpha, color.R, color.G, color.B), .68),
                new(Color.FromArgb(0, color.R, color.G, color.B), 1)
            }, new Point(0, 0), new Point(0, 137)) { MappingMode = BrushMappingMode.Absolute };
            fade.Freeze();
            Resources["GlassNavigationSurfaceBrush"] = fade;
        }
        else Resources["GlassNavigationSurfaceBrush"] = Brushes.Transparent;
        Resources["IconPlateBrush"] = Brushes.Transparent;
        if (clearGlass)
        {
            var color = ThemePalette.Brush("CanvasBrush").Color;
            const byte opacity = 124;
            var reading = new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(opacity, color.R, color.G, color.B), 0),
                new(Color.FromArgb(opacity, color.R, color.G, color.B), .77),
                new(Color.FromArgb(0, color.R, color.G, color.B), 1)
            }, new Point(0, 0), new Point(0, 238)) { MappingMode = BrushMappingMode.Absolute };
            reading.Freeze();
            Resources["GlassReadingSurfaceBrush"] = reading;
        }
        else Resources["GlassReadingSurfaceBrush"] = Brushes.Transparent;
        Resources["PanelFooterSurfaceBrush"] = clearGlass ? Brushes.Transparent : ThemePalette.Brush("SurfaceSubtleBrush");
        Resources["PanelFooterLineBrush"] = clearGlass ? Brushes.Transparent : ThemePalette.Brush("LineBrush");
        Resources["PanelFooterActionBrush"] = clearGlass ? Brushes.Transparent : ThemePalette.Brush("SelectionBrush");
        if (clearGlass)
        {
            Resources["FoldCreaseShadeBrush"] = Tint("TextPrimaryBrush", 12);
            Resources["FoldCreaseLightBrush"] = Tint("SurfaceBrush", 25);
        }
        else
        {
            Resources.Remove("FoldCreaseShadeBrush");
            Resources.Remove("FoldCreaseLightBrush");
        }
    }

    private static readonly Brush GlassCornerHighlights = CreateGlassCornerHighlights();

    private static Brush CreateGlassCornerHighlights()
    {
        // Mirror one compact reflection into the four corners of the inner rim.
        var reflection = new RadialGradientBrush
        {
            Center = new Point(0, 0), GradientOrigin = new Point(0, 0),
            RadiusX = .24, RadiusY = .34,
            GradientStops = new GradientStopCollection
            {
                new(Color.FromArgb(224, 244, 255, 255), 0),
                new(Color.FromArgb(152, 220, 251, 255), .24),
                new(Color.FromArgb(0, 182, 232, 250), 1)
            }
        };
        var corner = new GeometryDrawing(reflection, null, new RectangleGeometry(new Rect(0, 0, 1, 1)));
        var brush = new DrawingBrush(corner)
        {
            Viewport = new Rect(0, 0, .5, .5),
            TileMode = TileMode.FlipXY,
            Stretch = Stretch.Fill
        };
        brush.Freeze();
        return brush;
    }

    internal void ApplyPanelSurface(Brush surface, Brush title, double gridOpacity, double rulesOpacity)
    {
        Surface.Background = surface;
        TitleSurface.Background = title;
        PaperGrid.Opacity = gridOpacity;
        PaperRules.Opacity = rulesOpacity;
    }
}
