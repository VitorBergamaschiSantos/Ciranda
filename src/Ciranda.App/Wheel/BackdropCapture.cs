using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ciranda.Interop.Display;

namespace Ciranda.App.Wheel;

/// <summary>
/// The screen area behind the wheel, grabbed just before it is shown. The frosted style downsamples it 4×,
/// blurs it (3 box passes ≈ gaussian) and boosts saturation (iOS-like vibrancy); the liquid style uses it as is.
/// The wheel never moves while open, so one snapshot is exact; total cost is a few milliseconds.
/// </summary>
public static class BackdropCapture
{
    private const int Downsample = 4;

    /// <summary>Frosted backdrop for the "Vidro fosco" style (downsampled, blurred, more saturated).</summary>
    public static BitmapSource? Capture(PixelRect rect) => Grab(rect, Frost);

    /// <summary>
    /// The screen behind the wheel at full resolution and untouched, for the "Vidro líquido" style
    /// (<see cref="LiquidGlass"/> does the optics).
    /// </summary>
    public static BitmapSource? CaptureSharp(PixelRect rect) => Grab(rect, (bits, w, h) =>
    {
        var pixels = new byte[w * h * 4];
        Marshal.Copy(bits, pixels, 0, pixels.Length);
        for (int i = 3; i < pixels.Length; i += 4)
        {
            pixels[i] = 255;
        }

        var bitmap = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
        bitmap.Freeze();
        return bitmap;
    });

    private static BitmapSource? Grab(PixelRect rect, Func<IntPtr, int, int, BitmapSource> process)
    {
        int w = rect.Width;
        int h = rect.Height;
        if (w <= 0 || h <= 0)
        {
            return null;
        }

        IntPtr screen = GetDC(IntPtr.Zero);
        IntPtr memory = CreateCompatibleDC(screen);
        var info = new BITMAPINFO
        {
            biSize = Marshal.SizeOf<BITMAPINFO>(),
            biWidth = w,
            biHeight = -h, // top-down
            biPlanes = 1,
            biBitCount = 32,
        };
        IntPtr dib = CreateDIBSection(screen, ref info, 0, out IntPtr bits, IntPtr.Zero, 0);
        IntPtr old = SelectObject(memory, dib);
        try
        {
            if (!BitBlt(memory, 0, 0, w, h, screen, rect.Left, rect.Top, SRCCOPY))
            {
                return null;
            }

            return process(bits, w, h);
        }
        finally
        {
            SelectObject(memory, old);
            DeleteObject(dib);
            DeleteDC(memory);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    private static BitmapSource Frost(IntPtr bits, int w, int h)
    {
        int sw = Math.Max(1, w / Downsample);
        int sh = Math.Max(1, h / Downsample);
        var small = new float[sw * sh * 3];
        unsafe
        {
            byte* src = (byte*)bits;
            for (int y = 0; y < sh; y++)
            {
                for (int x = 0; x < sw; x++)
                {
                    float b = 0, g = 0, r = 0;
                    int count = 0;
                    for (int dy = 0; dy < Downsample; dy++)
                    {
                        int yy = (y * Downsample) + dy;
                        if (yy >= h)
                        {
                            break;
                        }

                        byte* row = src + (yy * w * 4);
                        for (int dx = 0; dx < Downsample; dx++)
                        {
                            int xx = (x * Downsample) + dx;
                            if (xx >= w)
                            {
                                break;
                            }

                            b += row[xx * 4];
                            g += row[(xx * 4) + 1];
                            r += row[(xx * 4) + 2];
                            count++;
                        }
                    }

                    int i = ((y * sw) + x) * 3;
                    small[i] = b / count;
                    small[i + 1] = g / count;
                    small[i + 2] = r / count;
                }
            }
        }

        for (int pass = 0; pass < 3; pass++)
        {
            BoxBlur(small, sw, sh, radius: 3);
        }

        var output = new byte[sw * sh * 4];
        for (int p = 0, o = 0; p < small.Length; p += 3, o += 4)
        {
            float b = small[p], g = small[p + 1], r = small[p + 2];
            float luma = (0.114f * b) + (0.587f * g) + (0.299f * r);
            const float saturation = 1.45f;
            output[o] = Clamp(luma + ((b - luma) * saturation));
            output[o + 1] = Clamp(luma + ((g - luma) * saturation));
            output[o + 2] = Clamp(luma + ((r - luma) * saturation));
            output[o + 3] = 255;
        }

        var bitmap = BitmapSource.Create(sw, sh, 96, 96, PixelFormats.Bgra32, null, output, sw * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private static byte Clamp(float v) => (byte)Math.Clamp((int)(v + 0.5f), 0, 255);

    /// <summary>Separable running-sum box blur on an RGB float buffer.</summary>
    private static void BoxBlur(float[] data, int w, int h, int radius)
    {
        var tmp = new float[data.Length];
        float norm = 1f / ((2 * radius) + 1);
        for (int y = 0; y < h; y++)
        {
            for (int c = 0; c < 3; c++)
            {
                float acc = 0;
                for (int k = -radius; k <= radius; k++)
                {
                    acc += data[(((y * w) + Math.Clamp(k, 0, w - 1)) * 3) + c];
                }

                for (int x = 0; x < w; x++)
                {
                    tmp[(((y * w) + x) * 3) + c] = acc * norm;
                    int add = Math.Min(w - 1, x + radius + 1);
                    int remove = Math.Max(0, x - radius);
                    acc += data[(((y * w) + add) * 3) + c] - data[(((y * w) + remove) * 3) + c];
                }
            }
        }

        for (int x = 0; x < w; x++)
        {
            for (int c = 0; c < 3; c++)
            {
                float acc = 0;
                for (int k = -radius; k <= radius; k++)
                {
                    acc += tmp[(((Math.Clamp(k, 0, h - 1) * w) + x) * 3) + c];
                }

                for (int y = 0; y < h; y++)
                {
                    data[(((y * w) + x) * 3) + c] = acc * norm;
                    int add = Math.Min(h - 1, y + radius + 1);
                    int remove = Math.Max(0, y - radius);
                    acc += tmp[(((add * w) + x) * 3) + c] - tmp[(((remove * w) + x) * 3) + c];
                }
            }
        }
    }

    private const uint SRCCOPY = 0x00CC0020;

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public int biSize;
        public int biWidth;
        public int biHeight;
        public short biPlanes;
        public short biBitCount;
        public int biCompression;
        public int biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public int biClrUsed;
        public int biClrImportant;
        public int bmiColors;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr ho);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr hdc, int x, int y, int cx, int cy, IntPtr hdcSrc, int x1, int y1, uint rop);
}
