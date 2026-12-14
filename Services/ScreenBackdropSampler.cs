using System.Runtime.InteropServices;
using TaskbarTimeline.Interop;

namespace TaskbarTimeline.Services;

public static class ScreenBackdropSampler
{
    private const double LightThreshold = 0.54;
    private const double DarkThreshold = 0.46;
    private const double NeutralThreshold = 0.50;

    public static double? SampleAverageLuminance(int centerScreenX, int bottomScreenY, int width = 9, int height = 4)
    {
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        IntPtr screenDc = IntPtr.Zero;
        IntPtr memDc = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr prevObj = IntPtr.Zero;

        try
        {
            IntPtr hMonitor = NativeMethods.MonitorFromPoint(
                new NativeMethods.POINT(centerScreenX, bottomScreenY),
                NativeMethods.MONITOR_DEFAULTTONEAREST);

            var mi = new NativeMethods.MONITORINFO
            {
                cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>()
            };

            int sampleW;
            int sampleH;
            int left;
            int top;

            if (NativeMethods.GetMonitorInfo(hMonitor, ref mi) &&
                mi.rcMonitor.Width > 0 &&
                mi.rcMonitor.Height > 0)
            {
                sampleW = Math.Min(width, mi.rcMonitor.Width);
                sampleH = Math.Min(height, mi.rcMonitor.Height);
                left = Math.Clamp(centerScreenX - sampleW / 2, mi.rcMonitor.Left, mi.rcMonitor.Right - sampleW);
                top = Math.Clamp(bottomScreenY - sampleH + 1, mi.rcMonitor.Top, mi.rcMonitor.Bottom - sampleH);
            }
            else
            {
                sampleW = width;
                sampleH = height;
                left = centerScreenX - sampleW / 2;
                top = bottomScreenY - sampleH + 1;
            }

            screenDc = NativeMethods.GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero)
            {
                return null;
            }

            memDc = NativeMethods.CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero)
            {
                return null;
            }

            hBitmap = NativeMethods.CreateCompatibleBitmap(screenDc, sampleW, sampleH);
            if (hBitmap == IntPtr.Zero)
            {
                return null;
            }

            prevObj = NativeMethods.SelectObject(memDc, hBitmap);
            if (!NativeMethods.BitBlt(memDc, 0, 0, sampleW, sampleH, screenDc, left, top, NativeMethods.SRCCOPY))
            {
                return null;
            }

            var bmi = new NativeMethods.BITMAPINFO
            {
                bmiHeader = new NativeMethods.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                    biWidth = sampleW,
                    biHeight = -sampleH,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = NativeMethods.BI_RGB
                }
            };

            int stride = sampleW * 4;
            byte[] buffer = new byte[stride * sampleH];
            int scanLines = NativeMethods.GetDIBits(
                memDc,
                hBitmap,
                0,
                (uint)sampleH,
                buffer,
                ref bmi,
                NativeMethods.DIB_RGB_COLORS);

            if (scanLines <= 0)
            {
                return null;
            }

            return ComputeAverageLuminanceFromBgra(buffer, sampleW, sampleH, stride);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (prevObj != IntPtr.Zero && memDc != IntPtr.Zero)
            {
                NativeMethods.SelectObject(memDc, prevObj);
            }

            if (hBitmap != IntPtr.Zero)
            {
                NativeMethods.DeleteObject(hBitmap);
            }

            if (memDc != IntPtr.Zero)
            {
                NativeMethods.DeleteDC(memDc);
            }

            if (screenDc != IntPtr.Zero)
            {
                NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }
    }

    public static double ComputeAverageLuminanceFromBgra(byte[] bgraBytes, int width, int height, int stride)
    {
        if (width <= 0 || height <= 0)
        {
            return 0.0;
        }

        double sum = 0.0;
        int count = width * height;
        for (int y = 0; y < height; y++)
        {
            int rowOffset = y * stride;
            for (int x = 0; x < width; x++)
            {
                int idx = rowOffset + x * 4;
                byte b = bgraBytes[idx];
                byte g = bgraBytes[idx + 1];
                byte r = bgraBytes[idx + 2];
                sum += (0.299 * r + 0.587 * g + 0.114 * b) / 255.0;
            }
        }

        return sum / count;
    }

    public static bool ResolveIsLightBackdrop(double normalizedLuminance, bool? previousIsLight)
    {
        if (previousIsLight == true)
        {
            return normalizedLuminance >= DarkThreshold;
        }

        if (previousIsLight == false)
        {
            return normalizedLuminance > LightThreshold;
        }

        return normalizedLuminance >= NeutralThreshold;
    }

    public static System.Windows.Media.Color ResolveMonochromeMarkerColor(bool isLightBackdrop)
    {
        return isLightBackdrop ? System.Windows.Media.Colors.Black : System.Windows.Media.Colors.White;
    }
}
