using System;
using System.Drawing;
using System.Drawing.Imaging;

namespace LanWebcam.VirtualCamera
{
    /// <summary>
    /// Converts a GDI+ bitmap into the bottom-up RGBA8 layout expected by
    /// UnityCapture. The only allocation is the destination buffer, which the
    /// caller can reuse between frames.
    /// </summary>
    public static class FrameConverter
    {
        public static void ToBottomUpRgba(Bitmap source, byte[] rgba, out int width, out int height)
        {
            if (source == null) throw new ArgumentNullException("source");
            if (rgba == null) throw new ArgumentNullException("rgba");

            width = source.Width;
            height = source.Height;
            if (width <= 0 || height <= 0) throw new ArgumentException("Пустой кадр.");

            int rowBytes = checked(width * 4);
            int needed = checked(rowBytes * height);
            if (rgba.Length < needed) throw new ArgumentException("Буфер кадра слишком мал.");

            BitmapData data = source.LockBits(
                new Rectangle(0, 0, width, height),
                ImageLockMode.ReadOnly,
                PixelFormat.Format32bppArgb);
            try
            {
                if (data.Stride <= 0)
                {
                    throw new InvalidOperationException("Неожиданный формат строк в кадре.");
                }

                unsafe
                {
                    byte* sourceBase = (byte*)data.Scan0;
                    fixed (byte* destinationBase = rgba)
                    {
                        for (int y = 0; y < height; y++)
                        {
                            // UnityCapture expects the first row to be the bottom row.
                            byte* sourceRow = sourceBase + (long)(height - 1 - y) * data.Stride;
                            uint* sourcePixels = (uint*)sourceRow;
                            uint* destinationPixels = (uint*)(destinationBase + (long)y * rowBytes);
                            for (int x = 0; x < width; x++)
                            {
                                uint bgra = sourcePixels[x];
                                destinationPixels[x] =
                                    0xFF000000u |
                                    ((bgra & 0x000000FFu) << 16) |
                                    (bgra & 0x0000FF00u) |
                                    ((bgra & 0x00FF0000u) >> 16);
                            }
                        }
                    }
                }
            }
            finally
            {
                source.UnlockBits(data);
            }
        }
    }
}
