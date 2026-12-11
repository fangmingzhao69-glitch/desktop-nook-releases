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
        // Unsupported composition keeps the readable opaque surface.
        // Leave a little alpha for the layered window to receive clicks on empty space.
        byte surfaceAlpha = glassTheme ? ThemePalette.IsDark ? (byte)3 : (byte)6 : crystal ? (byte)150 : glass ? (byte)170 : (byte)226;
        byte titleAlpha = glassTheme ? ThemePalette.IsDark ? (byte)55 : (byte)85 : glass ? (byte)130 : (byte)255;
        main.ApplyPanelSurface(new SolidColorBrush(Color.FromArgb(!paper && materialReady ? surfaceAlpha : (byte)255, canvas.R, canvas.G, canvas.B)),
            new SolidColorBrush(Color.FromArgb(glass && materialReady ? titleAlpha : (byte)255, title.R, title.G, title.B)), paper ? 1 : glass ? 0 : .32,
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
        GlassSheen.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, clearGlass ? "ClearSkySheenBrush" : "CrystalGlassSheenBrush");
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
        if (clearGlass)
        {
            TitleSurface.BorderBrush = Tint("SurfaceBrush", dark ? (byte)46 : (byte)94);
            var labelEdge = new DropShadowEffect
            {
                Color = dark ? Color.FromRgb(6, 19, 33) : Color.FromRgb(239, 250, 255),
                BlurRadius = 2.5,
                ShadowDepth = 0,
                Opacity = .88,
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
            ? dark ? new SolidColorBrush(Color.FromArgb(180, 12, 29, 46)) : Tint("CanvasBrush", 185)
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
            byte alpha = dark ? (byte)72 : (byte)103;
            var fade = new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(alpha, color.R, color.G, color.B), 0),
                new(Color.FromArgb(alpha, color.R, color.G, color.B), .32),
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
            byte opacity = dark ? (byte)73 : (byte)104;
            var reading = new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(opacity, color.R, color.G, color.B), 0),
                new(Color.FromArgb(opacity, color.R, color.G, color.B), .34),
                new(Color.FromArgb(0, color.R, color.G, color.B), 1)
            }, new Point(0, 0), new Point(0, 238)) { MappingMode = BrushMappingMode.Absolute };
            reading.Freeze();
            Resources["GlassReadingSurfaceBrush"] = reading;
        }
        else Resources["GlassReadingSurfaceBrush"] = Brushes.Transparent;
        Resources["PanelFooterSurfaceBrush"] = clearGlass ? Brushes.Transparent : ThemePalette.Brush("SurfaceSubtleBrush");
        Resources["PanelFooterLineBrush"] = clearGlass ? Brushes.Transparent : ThemePalette.Brush("LineBrush");
        Resources["PanelFooterActionBrush"] = clearGlass ? Brushes.Transparent : ThemePalette.Brush("SelectionBrush");
        Resources["GlassFooterLineBrush"] = clearGlass ? Tint("SurfaceBrush", dark ? (byte)55 : (byte)88) : Brushes.Transparent;
        if (clearGlass)
        {
            var footer = new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(dark ? (byte)28 : (byte)100, 228, 245, 255), 0),
                new(dark ? Colors.Transparent : Color.FromArgb(132, 237, 249, 255), .45),
                new(dark ? Color.FromArgb(42, 30, 67, 90) : Color.FromArgb(115, 222, 242, 253), 1)
            }, new Point(0, 0), new Point(0, 1));
            footer.Freeze();
            Resources["GlassFooterBrush"] = footer;
            Resources["FoldCreaseShadeBrush"] = Tint("TextPrimaryBrush", 12);
            Resources["FoldCreaseLightBrush"] = Tint("SurfaceBrush", 25);
        }
        else
        {
            Resources["GlassFooterBrush"] = Brushes.Transparent;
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
