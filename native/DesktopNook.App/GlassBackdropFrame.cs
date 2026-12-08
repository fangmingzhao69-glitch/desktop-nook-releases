using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DesktopNook.App;

// Only the already-soft background is reduced. Icons and text keep their native
// resolution. Pre-softening also avoids full-size WPF effect intermediates when
// the panel is rendered into an animation snapshot.
internal sealed class GlassBackdropFrame
{
    internal readonly record struct Rim(int Left, int Top, int Right, int Bottom, double Scale);

    private byte[]? _output, _scratch;
    private WriteableBitmap? _bitmap;
    internal long BufferBytes => (_output?.LongLength ?? 0) + (_scratch?.LongLength ?? 0);
    internal void Clear() { _output = null; _scratch = null; _bitmap = null; }

    internal BitmapSource Create(byte[] pixels, int width, int height, int stride, double radius, Rim? rim = null)
    {
        const int reduction = 3;
        int w = (width + reduction - 1) / reduction, h = (height + reduction - 1) / reduction;
        int bytes = checked(w * h * 4);
        if (_output?.Length != bytes) { _output = new byte[bytes]; _scratch = new byte[bytes]; }
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int b = 0, g = 0, r = 0, count = 0;
                for (int yy = y * reduction; yy < Math.Min(height, (y + 1) * reduction); yy++)
                    for (int xx = x * reduction; xx < Math.Min(width, (x + 1) * reduction); xx++)
                    { int p = yy * stride + xx * 4; b += pixels[p]; g += pixels[p + 1]; r += pixels[p + 2]; count++; }
                int at = (y * w + x) * 4;
                _output![at] = (byte)(b / count); _output[at + 1] = (byte)(g / count);
                _output[at + 2] = (byte)(r / count); _output[at + 3] = 255;
            }

        // Three boxes approximate a Gaussian. A uniform integer box [-r,r]
        // has variance r(r+1)/3; mix adjacent radii to match the target variance.
        double sigma = radius / (3 * reduction);
        int low = Math.Clamp((int)Math.Floor((Math.Sqrt(1 + 4 * sigma * sigma) - 1) / 2), 0, 16);
        int higher = Math.Clamp((int)Math.Round((sigma * sigma - low * (low + 1)) * 3 / (2 * (low + 1))), 0, 3);
        for (int pass = 0; pass < 3; pass++)
        {
            int box = low + (pass < higher ? 1 : 0);
            Blur(_output!, _scratch!, w, h, box, true);
            Blur(_scratch!, _output!, w, h, box, false);
        }
        if (_bitmap is null || _bitmap.PixelWidth != w || _bitmap.PixelHeight != h)
            _bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
        byte[] frame = _output!;
        if (rim is { } edge)
        {
            RefractRim(frame, _scratch!, w, h, reduction, edge);
            frame = _scratch!;
        }
        _bitmap.WritePixels(new System.Windows.Int32Rect(0, 0, w, h), frame, w * 4, 0);
        return _bitmap;
    }

    private static void RefractRim(byte[] source, byte[] destination, int width, int height, int reduction, Rim rim)
    {
        // Reuse the blur workspace. Only the perimeter of the panel needs resampling.
        Buffer.BlockCopy(source, 0, destination, 0, source.Length);
        double scale = rim.Scale / reduction;
        double band = 12 * scale, corner = 13 * scale;
        double left = rim.Left / (double)reduction, right = rim.Right / (double)reduction;
        double top = rim.Top / (double)reduction, bottom = rim.Bottom / (double)reduction;
        int xStart = Math.Max(0, (int)Math.Floor(left)), xEnd = Math.Min(width, (int)Math.Ceiling(right));
        int yStart = Math.Max(0, (int)Math.Floor(top)), yEnd = Math.Min(height, (int)Math.Ceiling(bottom));
        int innerStart = Math.Clamp((int)Math.Ceiling(left + band + corner), xStart, xEnd);
        int innerEnd = Math.Clamp((int)Math.Floor(right - band - corner), innerStart, xEnd);
        double centerX = (left + right) / 2, centerY = (top + bottom) / 2;
        for (int y = yStart; y < yEnd; y++)
        {
            bool middle = y >= top + band + corner && y < bottom - band - corner;
            for (int x = xStart; x < xEnd; x++)
            {
                if (middle && x == innerStart && innerEnd > innerStart) x = innerEnd;
                if (x >= xEnd) break;
                double dx = x + .5 - centerX, dy = y + .5 - centerY;
                double qx = Math.Abs(dx) - (right - left) / 2 + corner;
                double qy = Math.Abs(dy) - (bottom - top) / 2 + corner;
                double ox = Math.Max(qx, 0), oy = Math.Max(qy, 0);
                double length = Math.Sqrt(ox * ox + oy * oy);
                double distance = corner - length - Math.Min(0, Math.Max(qx, qy));
                if (distance < 0 || distance >= band) continue;

                double nx = length > 0 ? Math.Sign(dx) * ox / length : qx > qy ? Math.Sign(dx) : 0;
                double ny = length > 0 ? Math.Sign(dy) * oy / length : qy >= qx ? Math.Sign(dy) : 0;
                double depth = 1 - distance / band;
                double offset = 8 * scale * depth * depth;
                double sx = Math.Clamp(x - nx * offset, 0, width - 1);
                double sy = Math.Clamp(y - ny * offset, 0, height - 1);
                int x0 = (int)sx, y0 = (int)sy;
                int x1 = Math.Min(x0 + 1, width - 1), y1 = Math.Min(y0 + 1, height - 1);
                double fx = sx - x0, fy = sy - y0;
                double lowerLight = Math.Max(0, .46 * nx + .54 * ny);
                double lip = 1 - .12 * lowerLight * Math.Max(0, 1 - Math.Abs(distance / scale - 5) / 4);
                int target = (y * width + x) * 4;
                for (int channel = 0; channel < 3; channel++)
                {
                    double upper = source[(y0 * width + x0) * 4 + channel] * (1 - fx) + source[(y0 * width + x1) * 4 + channel] * fx;
                    double lower = source[(y1 * width + x0) * 4 + channel] * (1 - fx) + source[(y1 * width + x1) * 4 + channel] * fx;
                    destination[target + channel] = (byte)Math.Round((upper * (1 - fy) + lower * fy) * lip);
                }
            }
        }
    }

    private static void Blur(byte[] source, byte[] target, int width, int height, int radius, bool horizontal)
    {
        int stride = width * 4, count = horizontal ? height : width, length = horizontal ? width : height;
        int step = horizontal ? 4 : stride, divisor = 2 * radius + 1;
        for (int line = 0; line < count; line++)
        {
            int start = horizontal ? line * stride : line * 4;
            int b = 0, g = 0, r = 0;
            for (int k = -radius; k <= radius; k++)
            { int p = start + Math.Clamp(k, 0, length - 1) * step; b += source[p]; g += source[p + 1]; r += source[p + 2]; }
            for (int position = 0; position < length; position++)
            {
                int at = start + position * step;
                target[at] = (byte)(b / divisor); target[at + 1] = (byte)(g / divisor);
                target[at + 2] = (byte)(r / divisor); target[at + 3] = 255;
                int remove = start + Math.Clamp(position - radius, 0, length - 1) * step;
                int add = start + Math.Clamp(position + radius + 1, 0, length - 1) * step;
                b += source[add] - source[remove]; g += source[add + 1] - source[remove + 1]; r += source[add + 2] - source[remove + 2];
            }
        }
    }
}
