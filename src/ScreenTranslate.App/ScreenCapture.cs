using System.ComponentModel;
using System.Runtime.InteropServices;
using ScreenTranslate.Core.Imaging;

namespace ScreenTranslate.App;

internal static class ScreenCapture
{
    /// <summary>The monitor the mouse is on, in physical pixels.</summary>
    public static PixelRect MonitorUnderCursor()
    {
        Native.GetCursorPos(out var p);
        var b = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(p.X, p.Y)).Bounds;
        return new PixelRect(b.X, b.Y, b.Width, b.Height);
    }

    /// <summary>Display scaling of the monitor the mouse is on: 1.5 for 150 %.</summary>
    public static double ScaleUnderCursor()
    {
        const uint nearest = 2;
        Native.GetCursorPos(out var p);
        return Native.GetDpiForMonitor(Native.MonitorFromPoint(p, nearest), 0, out uint dpi, out _) == 0 ? dpi / 96.0 : 1;
    }

    public static ScreenImage Capture(PixelRect area)
    {
        var image = new ScreenImage(area.Width, area.Height, new byte[area.Width * area.Height * 4]);
        CaptureInto(area, image);
        return image;
    }

    public static void CaptureInto(PixelRect area, ScreenImage image)
    {
        nint screen = Native.GetDC(0), memory = Native.CreateCompatibleDC(screen), bitmap = 0, previous = 0;
        try
        {
            var info = new Native.BitmapInfo
            {
                Size = 40, Width = area.Width, Height = -area.Height, Planes = 1, BitCount = 32,
            };
            bitmap = Native.CreateDIBSection(screen, info, 0, out nint bits, 0, 0);
            if (bitmap == 0) throw new Win32Exception("화면을 담을 메모리를 만들지 못했습니다.");
            previous = Native.SelectObject(memory, bitmap);
            if (!Native.BitBlt(memory, 0, 0, area.Width, area.Height, screen, area.X, area.Y, Native.SrcCopy | Native.CaptureBlt))
                throw new Win32Exception();
            Marshal.Copy(bits, image.Pixels, 0, image.Pixels.Length);
        }
        finally
        {
            if (previous != 0) Native.SelectObject(memory, previous);
            if (bitmap != 0) Native.DeleteObject(bitmap);
            Native.DeleteDC(memory);
            Native.ReleaseDC(0, screen);
        }
    }
}
