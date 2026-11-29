using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Ciranda.Interop.Shell;

/// <summary>Explorer thumbnails/icons for any path (IShellItemImageFactory), as frozen WPF bitmaps with alpha.</summary>
public static class ShellImages
{
    [Flags]
    private enum Siigbf
    {
        ResizeToFit = 0,
        BiggerSizeOk = 0x1,
        IconOnly = 0x4,
    }

    /// <summary>The thumbnail (or the file type icon) at about <paramref name="size"/> pixels; null when the shell has none.</summary>
    public static BitmapSource? Get(string path, int size, bool iconOnly = false)
    {
        IShellItemImageFactory? factory = null;
        IntPtr hbitmap = IntPtr.Zero;
        try
        {
            int hr = SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out factory);
            if (hr != 0 || factory is null)
            {
                return null;
            }

            var flags = Siigbf.BiggerSizeOk | (iconOnly ? Siigbf.IconOnly : Siigbf.ResizeToFit);
            if (factory.GetImage(new NativeSize { Width = size, Height = size }, flags, out hbitmap) != 0 || hbitmap == IntPtr.Zero)
            {
                return null;
            }

            return ToBitmapSource(hbitmap);
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or InvalidCastException)
        {
            return null;
        }
        finally
        {
            if (hbitmap != IntPtr.Zero)
            {
                DeleteObject(hbitmap);
            }

            if (factory is not null)
            {
                Marshal.ReleaseComObject(factory);
            }
        }
    }

    /// <summary>
    /// Reads the 32-bit DIB section directly: CreateBitmapSourceFromHBitmap drops the alpha channel, which turns
    /// transparent icon corners black.
    /// </summary>
    private static BitmapSource ToBitmapSource(IntPtr hbitmap)
    {
        if (GetObject(hbitmap, Marshal.SizeOf<DibSection>(), out var dib) != 0 && dib.Bitmap.Bits != IntPtr.Zero && dib.Bitmap.BitsPixel == 32)
        {
            int width = dib.Bitmap.Width, height = Math.Abs(dib.Bitmap.Height), stride = dib.Bitmap.WidthBytes;
            var pixels = new byte[stride * height];
            Marshal.Copy(dib.Bitmap.Bits, pixels, 0, pixels.Length);
            if (dib.Header.Height > 0)
            {
                // Bottom-up DIB: flip rows.
                var row = new byte[stride];
                for (int top = 0, bottom = height - 1; top < bottom; top++, bottom--)
                {
                    Buffer.BlockCopy(pixels, top * stride, row, 0, stride);
                    Buffer.BlockCopy(pixels, bottom * stride, pixels, top * stride, stride);
                    Buffer.BlockCopy(row, 0, pixels, bottom * stride, stride);
                }
            }

            bool hasAlpha = false;
            for (int i = 3; i < pixels.Length; i += 4)
            {
                if (pixels[i] != 0)
                {
                    hasAlpha = true;
                    break;
                }
            }

            var source = BitmapSource.Create(width, height, 96, 96, hasAlpha ? PixelFormats.Pbgra32 : PixelFormats.Bgr32, null, pixels, stride);
            source.Freeze();
            return source;
        }

        var fallback = Imaging.CreateBitmapSourceFromHBitmap(hbitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        fallback.Freeze();
        return fallback;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize
    {
        public int Width;
        public int Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeBitmap
    {
        public int Type;
        public int Width;
        public int Height;
        public int WidthBytes;
        public ushort Planes;
        public ushort BitsPixel;
        public IntPtr Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DibSection
    {
        public NativeBitmap Bitmap;
        public BitmapInfoHeader Header;
        public uint BitFields0;
        public uint BitFields1;
        public uint BitFields2;
        public IntPtr Section;
        public uint Offset;
    }

    [ComImport]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(NativeSize size, Siigbf flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IShellItemImageFactory? item);

    [DllImport("gdi32.dll")]
    private static extern int GetObject(IntPtr handle, int size, out DibSection dib);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);
}
