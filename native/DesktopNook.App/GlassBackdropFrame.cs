using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DesktopNook.App;

// Only the already-soft background is reduced. Icons and text keep their native
// resolution. Pre-softening also avoids full-size WPF effect intermediates when
// the panel is rendered into an animation snapshot.
internal sealed class GlassBackdropFrame
{
    private byte[]? _output, _scratch;
    private WriteableBitmap? _bitmap;
    internal long BufferBytes => (_output?.LongLength ?? 0) + (_scratch?.LongLength ?? 0);
    internal void Clear() { _output = null; _scratch = null; _bitmap = null; }

    internal BitmapSource Create(byte[] pixels, int width, int height, int stride, double radius)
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
        _bitmap.WritePixels(new System.Windows.Int32Rect(0, 0, w, h), _output!, w * 4, 0);
        return _bitmap;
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
