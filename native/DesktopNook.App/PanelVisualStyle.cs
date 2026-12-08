using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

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
        byte surfaceAlpha = glassTheme ? ThemePalette.IsDark ? (byte)64 : (byte)76 : crystal ? (byte)150 : glass ? (byte)170 : (byte)226;
        byte titleAlpha = glassTheme ? ThemePalette.IsDark ? (byte)170 : (byte)165 : glass ? (byte)130 : (byte)255;
        main.ApplyPanelSurface(new SolidColorBrush(Color.FromArgb(!paper && materialReady && !glassTheme ? surfaceAlpha : (byte)255, canvas.R, canvas.G, canvas.B)),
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
    private GlassMaterialSurface? _glassMaterial;
    internal GlassMaterialSurface? GlassMaterial => _glassMaterial;
    internal void SetGlassBackdrop(ImageSource? image, Thickness margin)
    {
        GlassBackdropImage.Source = image;
        GlassBackdropImage.Margin = margin;
        GlassBackdropLayer.Visibility = image is null ? Visibility.Collapsed : Visibility.Visible;
        if (ThemePalette.Family.IsGlass && !SystemParameters.HighContrast)
            Surface.Background = image is null ? ThemePalette.Brush("CanvasBrush") : Brushes.Transparent;
    }
    internal void ApplyGlassDetails(bool enabled)
    {
        GlassSheen.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        bool clearGlass = enabled && ThemePalette.Family.IsGlass;
        GlassSheen.Opacity = clearGlass ? .5 : 1;
        Surface.BorderBrush = clearGlass
            ? new LinearGradientBrush(new GradientStopCollection { new(Color.FromArgb(180,255,255,255),0),
                new(Color.FromArgb(88,244,250,255),.22), new(Color.FromArgb(25,244,250,255),.54),
                new(Color.FromArgb(48,11,36,48),.84), new(Color.FromArgb(95,223,244,253),1) },new Point(0,0),new Point(.6,1))
            : enabled ? new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)) : ThemePalette.Brush("FoldEdgeBrush");
        Brush Tint(string key, byte alpha)
        {
            var color = ThemePalette.Brush(key).Color;
            var brush = new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
            brush.Freeze();
            return brush;
        }
        Resources["NoteSurfaceBrush"] = clearGlass ? Tint("CanvasBrush", ThemePalette.IsDark ? (byte)175 : (byte)170) : enabled ? Tint("SurfaceBrush", 210) : ThemePalette.Brush("SurfaceBrush");
        Resources["NoteBorderBrush"] = clearGlass ? Tint("TextPrimaryBrush", 24) : ThemePalette.Brush("LineBrush");
        Resources["NoteAccentThickness"] = clearGlass ? new Thickness(0) : new Thickness(3,0,0,0);
        Resources["NoteMetaBrush"] = clearGlass ? Tint("SurfaceBrush", 25) : ThemePalette.Brush("SurfaceSubtleBrush");
        if (clearGlass)
        {
            var color = ThemePalette.Brush("CanvasBrush").Color;
            byte alpha = ThemePalette.IsDark ? (byte)168 : (byte)165;
            var fade = new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(alpha, color.R, color.G, color.B), 0),
                new(Color.FromArgb(alpha, color.R, color.G, color.B), .62),
                new(Color.FromArgb(0, color.R, color.G, color.B), 1)
            }, new Point(0, 0), new Point(0, 144)) { MappingMode = BrushMappingMode.Absolute };
            fade.Freeze();
            Resources["GlassNavigationSurfaceBrush"] = fade;
        }
        else Resources["GlassNavigationSurfaceBrush"] = Brushes.Transparent;
        Resources["IconPlateBrush"] = Brushes.Transparent;
        if (clearGlass)
        {
            var color = ThemePalette.Brush("CanvasBrush").Color;
            byte opacity = ThemePalette.IsDark ? (byte)163 : (byte)160;
            var reading = new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(opacity, color.R, color.G, color.B), 0),
                new(Color.FromArgb(opacity, color.R, color.G, color.B), .72),
                new(Color.FromArgb(32, color.R, color.G, color.B), 1)
            }, new Point(0, 0), new Point(0, 238)) { MappingMode = BrushMappingMode.Absolute };
            reading.Freeze();
            Resources["GlassReadingSurfaceBrush"] = reading;
        }
        else Resources["GlassReadingSurfaceBrush"] = Brushes.Transparent;
        bool dark = ThemePalette.IsDark;
        Resources["PanelFooterSurfaceBrush"] = clearGlass ? Brushes.Transparent : ThemePalette.Brush("SurfaceSubtleBrush");
        Resources["PanelFooterLineBrush"] = clearGlass ? Brushes.Transparent : ThemePalette.Brush("LineBrush");
        Resources["PanelFooterActionBrush"] = clearGlass ? Brushes.Transparent : ThemePalette.Brush("SelectionBrush");
        Resources["GlassFooterLineBrush"] = clearGlass ? Tint("SurfaceBrush", dark ? (byte)55 : (byte)88) : Brushes.Transparent;
        if (clearGlass)
        {
            var footer = new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(dark ? (byte)28 : (byte)44, 228, 245, 255), 0),
                new(Colors.Transparent, .45),
                new(Color.FromArgb(dark ? (byte)42 : (byte)36, 30, 67, 90), 1)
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
        // Keep the open launcher area clear; navigation, captions and notes
        // receive local reading surfaces instead of a dense full-panel tint.
        GlassBackdropTint.Fill = Tint("CanvasBrush", ThemePalette.IsDark ? (byte)92 : (byte)80);
        if (clearGlass) (_glassMaterial ??= new GlassMaterialSurface(this)).Enable(true);
        else _glassMaterial?.Enable(false);
    }

    internal void ApplyPanelSurface(Brush surface, Brush title, double gridOpacity, double rulesOpacity)
    {
        Surface.Background = surface;
        TitleSurface.Background = title;
        PaperGrid.Opacity = gridOpacity;
        PaperRules.Opacity = rulesOpacity;
    }
}
