using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using XRiftPhotoOrganizer.Core.Services;

namespace XRiftPhotoOrganizer.App.Resources;

public static class AppIconGenerator
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public static Icon CreateTrayIcon(WatcherState state)
    {
        const int size = 32;
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);

            Color topColor = state == WatcherState.Paused
                ? Color.FromArgb(255, 100, 116, 139)
                : Color.FromArgb(255, 139, 92, 246);
            Color bottomColor = state == WatcherState.Paused
                ? Color.FromArgb(255, 71, 85, 105)
                : Color.FromArgb(255, 79, 70, 229);

            using (var bgPath = CreateRoundedRect(1.5f, 1.5f, size - 3f, size - 3f, 7f))
            using (var bgBrush = new LinearGradientBrush(new PointF(0, 0), new PointF(size, size), topColor, bottomColor))
            {
                g.FillPath(bgBrush, bgPath);
            }

            // Camera body
            using (var camPath = CreateRoundedRect(6f, 11f, 20f, 13f, 2.5f))
            using (var whiteBrush = new SolidBrush(Color.White))
            {
                g.FillPath(whiteBrush, camPath);
                g.FillRectangle(whiteBrush, 12f, 8.5f, 8f, 3.2f);
            }

            // Lens
            using (var lensBrush = new SolidBrush(bottomColor))
            using (var innerBrush = new SolidBrush(Color.FromArgb(255, 224, 231, 255)))
            {
                g.FillEllipse(lensBrush, 12f, 13.5f, 8f, 8f);
                g.FillEllipse(innerBrush, 14f, 15.5f, 4f, 4f);
            }

            // Status indicator dot (bottom-right)
            Color dotColor = state switch
            {
                WatcherState.Running => Color.FromArgb(255, 34, 197, 94),
                WatcherState.Paused => Color.FromArgb(255, 245, 158, 11),
                WatcherState.Error => Color.FromArgb(255, 239, 68, 68),
                _ => Color.FromArgb(255, 148, 163, 184)
            };

            using (var borderBrush = new SolidBrush(Color.White))
            using (var dotBrush = new SolidBrush(dotColor))
            {
                g.FillEllipse(borderBrush, 20f, 20f, 11f, 11f);
                g.FillEllipse(dotBrush, 21.5f, 21.5f, 8f, 8f);
            }
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var tempIcon = Icon.FromHandle(hIcon);
            return (Icon)tempIcon.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static GraphicsPath CreateRoundedRect(float x, float y, float width, float height, float radius)
    {
        float d = radius * 2f;
        var path = new GraphicsPath();
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + width - d, y, d, d, 270, 90);
        path.AddArc(x + width - d, y + height - d, d, d, 0, 90);
        path.AddArc(x, y + height - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
