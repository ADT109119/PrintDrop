using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace PDFSaver.UI;

/// <summary>
/// Programmatically renders high-DPI tray and window icons without external .ico dependencies.
/// </summary>
public static class AppIcons
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public static Icon CreateNormalIcon() => CreateIconInternal(isWarning: false);
    public static Icon CreateWarningIcon() => CreateIconInternal(isWarning: true);

    private static Icon CreateIconInternal(bool isWarning)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            // Document body
            using var pageBrush = new SolidBrush(Color.FromArgb(250, 252, 255));
            using var borderPen = new Pen(Color.FromArgb(24, 90, 157), 2f);
            var pageRect = new Rectangle(4, 2, 22, 27);
            g.FillRectangle(pageBrush, pageRect);
            g.DrawRectangle(borderPen, pageRect);

            // Accent PDF banner
            using var bannerBrush = new SolidBrush(Color.FromArgb(22, 118, 210));
            g.FillRectangle(bannerBrush, 5, 6, 20, 9);

            using var font = new Font("Segoe UI", 6.5f, FontStyle.Bold, GraphicsUnit.Point);
            using var whiteBrush = new SolidBrush(Color.White);
            g.DrawString("PDF", font, whiteBrush, 6.2f, 5.8f);

            // Lines on page
            using var linePen = new Pen(Color.FromArgb(145, 165, 188), 1.6f);
            g.DrawLine(linePen, 8, 19, 22, 19);
            g.DrawLine(linePen, 8, 23, 19, 23);

            if (isWarning)
            {
                using var warnBrush = new SolidBrush(Color.FromArgb(230, 126, 34));
                using var warnBorder = new Pen(Color.White, 1.5f);
                g.FillEllipse(warnBrush, 18, 18, 13, 13);
                g.DrawEllipse(warnBorder, 18, 18, 13, 13);
                using var bangFont = new Font("Segoe UI", 7.5f, FontStyle.Bold, GraphicsUnit.Point);
                g.DrawString("!", bangFont, whiteBrush, 22.3f, 18.2f);
            }
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }
}
