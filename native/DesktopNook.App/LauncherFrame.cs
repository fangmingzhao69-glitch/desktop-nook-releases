using System.IO;
using System.IO.MemoryMappedFiles;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopNook.Core;

namespace DesktopNook.App;

// Only the panel's own foreground is shared. Windows still composites the real
// desktop underneath it. No desktop pixels or note images are written to disk.
internal sealed class LauncherFrame : IDisposable
{
    private const int MetadataBytes = 65536;
    private const int PixelBudget = 8 * 1024 * 1024;
    private readonly MemoryMappedFile _mapping;
    private readonly List<Tile> _tiles = [];
    private readonly long[] _stamps;
    private readonly string _data;
    internal string Name { get; }
    internal int Left { get; }
    internal int Top { get; }
    internal int Width { get; }
    internal int Height { get; }
    internal bool Pinned { get; }
    internal bool IsOnScreen(int x, int y) => x >= 0 && y >= 0 && x < Width && y < Height;
    internal nint Section => _mapping.SafeMemoryMappedFileHandle.DangerousGetHandle();
    internal const uint PixelOffset = MetadataBytes;

    internal readonly record struct Tile(int Left, int Top, int Right, int Bottom, string Id)
    {
        internal bool Contains(int x, int y) => x >= Left && y >= Top && x < Right && y < Bottom;
    }

    private static long[] Stamps(string data) =>
    [
        File.GetLastWriteTimeUtc(Path.Combine(data, "state.json")).Ticks,
        File.GetLastWriteTimeUtc(Path.Combine(data, "item-order.json")).Ticks,
        File.GetLastWriteTimeUtc(Path.Combine(data, "preferences.json")).Ticks,
        File.GetLastWriteTimeUtc(Path.Combine(data, "Notes", "notes.json")).Ticks
    ];

    internal bool Current
    {
        get
        {
            try { return _stamps.SequenceEqual(Stamps(_data)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        }
    }
    internal string? ItemAt(int x, int y)
    {
        foreach (var tile in _tiles)
            if (tile.Contains(x, y)) return tile.Id;
        return null;
    }

    private LauncherFrame(MemoryMappedFile mapping, string name, string data, BinaryReader input)
    {
        _mapping = mapping;
        Name = name;
        _data = data;
        Left = input.ReadInt32();
        Top = input.ReadInt32();
        Width = input.ReadInt32();
        Height = input.ReadInt32();
        Pinned = input.ReadBoolean();
        if (Width is < 1 or > 8192 || Height is < 1 or > 8192 || (long)Width * Height * 4 > PixelBudget)
            throw new InvalidDataException();
        _stamps = [input.ReadInt64(), input.ReadInt64(), input.ReadInt64(), input.ReadInt64()];
        int count = input.ReadInt32();
        if (count is < 0 or > 512) throw new InvalidDataException();
        for (int i = 0; i < count; i++)
            _tiles.Add(new(input.ReadInt32(), input.ReadInt32(), input.ReadInt32(), input.ReadInt32(), input.ReadString()));
    }

    internal static LauncherFrame? Open(string name, string data)
    {
        if (!Guid.TryParseExact(name, "N", out _)) return null;
        var mapping = MemoryMappedFile.OpenExisting(@"Local\DesktopNook-Panel-" + name);
        try
        {
            using var input = new BinaryReader(mapping.CreateViewStream(0, MetadataBytes, MemoryMappedFileAccess.Read));
            return new(mapping, name, data, input);
        }
        catch { mapping.Dispose(); throw; }
    }

    internal static LauncherFrame? Capture(MainWindow main, Point origin, IEnumerable<Button> buttons)
    {
        var surface = main.Surface;
        var dpi = VisualTreeHelper.GetDpi(main);
        int width = (int)Math.Round(surface.ActualWidth * dpi.DpiScaleX);
        int height = (int)Math.Round(surface.ActualHeight * dpi.DpiScaleY);
        if (width < 300 || height < 200 || (long)width * height * 4 > PixelBudget) return null;
        var viewer = main.IconsScroll;
        var viewport = viewer.TransformToAncestor(surface).TransformBounds(new Rect(0, 0, viewer.ViewportWidth, viewer.ViewportHeight));
        var tiles = new List<Tile>();
        foreach (var button in buttons)
        {
            if (button.Tag is not NookItem item) continue;
            if (!Guid.TryParseExact(item.Id, "N", out _)) return null;
            var rect = Rect.Intersect(viewport, button.TransformToAncestor(surface).TransformBounds(new Rect(button.RenderSize)));
            if (rect.IsEmpty || rect.Width < 1 || rect.Height < 1) continue;
            tiles.Add(new((int)(rect.Left * dpi.DpiScaleX), (int)(rect.Top * dpi.DpiScaleY),
                (int)(rect.Right * dpi.DpiScaleX), (int)(rect.Bottom * dpi.DpiScaleY), item.Id));
        }
        void AddAction(Button button, string action)
        {
            Rect rect = button.TransformToAncestor(surface).TransformBounds(new Rect(button.RenderSize));
            tiles.Add(new((int)(rect.Left * dpi.DpiScaleX), (int)(rect.Top * dpi.DpiScaleY),
                (int)(rect.Right * dpi.DpiScaleX), (int)(rect.Bottom * dpi.DpiScaleY), action));
        }
        if (tiles.Count > 510 || (main.VisibleCount != 0 && tiles.Count == 0)) return null;
        AddAction(main.ClosePanelButton, "close");
        AddAction(main.HidePanelButton, "minimize");
        string name = Guid.NewGuid().ToString("N");
        using var map = MemoryMappedFile.CreateNew(@"Local\DesktopNook-Panel-" + name, MetadataBytes + width * height * 4);
        using (var output = new BinaryWriter(map.CreateViewStream(0, MetadataBytes)))
        {
            output.Write((int)Math.Round(origin.X));
            output.Write((int)Math.Round(origin.Y));
            output.Write(width);
            output.Write(height);
            output.Write(App.Options.PanelPinned || (App.IsSandbox && main.KeepOpenForVerification));
            foreach (var stamp in Stamps(main.Store.DataDirectory)) output.Write(stamp);
            output.Write(tiles.Count);
            foreach (var tile in tiles)
            {
                output.Write(tile.Left); output.Write(tile.Top);
                output.Write(tile.Right); output.Write(tile.Bottom);
                output.Write(tile.Id);
            }
        }
        var image = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        image.Render(surface);
        using (var pixels = map.CreateViewAccessor(MetadataBytes, width * height * 4))
            image.CopyPixels(Int32Rect.Empty, pixels.SafeMemoryMappedViewHandle.DangerousGetHandle(), width * height * 4, width * 4);
        return Open(name, main.Store.DataDirectory);
    }

    internal void Launch(string id, string? sandbox)
    {
        if (!Current) throw new IOException("收纳目录已更新。");
        var desktops = sandbox is null
            ? new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory) }
            : [Path.Combine(sandbox, "Desktop")];
        IRecycleBin recycle = sandbox is null ? new WindowsRecycleBin() : new SandboxRecycle(sandbox);
        var store = new NookStore(_data, desktops, recycle, storeAllPayloads: sandbox is null || File.Exists(Path.Combine(_data, "storage.json")));
        var item = store.State.Items.Single(candidate => candidate.Id == id);
        if (!Current) throw new IOException("收纳目录已更新。");
        ItemLauncher.Launch(store, item);
    }

    public void Dispose() => _mapping.Dispose();
}

public partial class MainWindow
{
    private LauncherFrame? _launcherFrame;
    private Point? _lastPanelOrigin;

    private void RememberPanelLocation()
    {
        if (IsLoaded && WindowState == WindowState.Normal && IsVisible && !ContentParked)
        {
            var location = PointToScreen(new Point());
            // Windows briefly reports the minimized sentinel before StateChanged.
            if (location.X != -32000 || location.Y != -32000) _lastPanelOrigin = location;
        }
    }

    private void PrepareInitialLauncher()
    {
        if (_lastPanelOrigin is not null || !_notesVisualsParked || !CanCacheLauncher) return;
        var anchor = TaskbarPlacement.Fallback();
        var position = TaskbarPlacement.Calculate(anchor, PreferredWindowSize.Width, PreferredWindowSize.Height);
        var dpi = VisualTreeHelper.GetDpi(this);
        if (Math.Abs(dpi.PixelsPerInchX - anchor.Dpi) > .01) return;
        RestoreNotesVisuals();
        _lastPanelOrigin = position.TopLeft;
        Surface.Width = position.Width / dpi.DpiScaleX;
        Surface.Height = position.Height / dpi.DpiScaleY;
        UpdateNotesColumns();
        UpdateIconColumns();
        Surface.Measure(new Size(Surface.Width, Surface.Height));
        Surface.Arrange(new Rect(0, 0, Surface.Width, Surface.Height));
        UpdateNotesColumns();
        UpdateIconColumns();
        Surface.UpdateLayout();
        foreach (var icon in FindVisualChildren<ShellIcon>(Icons)) icon.PrimeForReveal(this);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SystemParametersInfoW(uint action, uint parameter, out int value, uint flags);
    private static bool ScreenReaderRunning() => SystemParametersInfoW(70, 0, out int running, 0) && running != 0;

    private static bool CanCacheLauncher =>
        !SystemParameters.HighContrast && !ScreenReaderRunning() &&
        (!App.IsSandbox || (Environment.GetCommandLineArgs().Contains("--standby-test") &&
            !Environment.GetCommandLineArgs().Contains("--data-root")));

    private void PrepareLauncherFrame()
    {
        _launcherFrame?.Dispose();
        _launcherFrame = null;
        if (_lastPanelOrigin is not { } origin || _notesDirty || _notesWrite is not null ||
            _notesComposing || _notesVisualsParked || _showNotesArchive || !CanCacheLauncher) return;
        try
        {
            if (WindowState == WindowState.Minimized)
            {
                foreach (var icon in FindVisualChildren<ShellIcon>(Icons))
                {
                    icon.Pause();
                    icon.PrimeForReveal(this);
                }
            }
            Surface.UpdateLayout();
            _launcherFrame = LauncherFrame.Capture(this, origin, FindVisualChildren<Button>(Icons));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or System.Runtime.InteropServices.COMException or NotSupportedException)
        {
            // An unavailable frame falls back to the normal WPF launch.
        }
    }
}
