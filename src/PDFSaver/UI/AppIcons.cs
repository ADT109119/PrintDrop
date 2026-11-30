using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace PDFSaver.UI;

/// <summary>
/// Loads high-DPI tray and window icons from embedded PrintDrop icon assets, with warning badge overlay support.
/// </summary>
public static class AppIcons
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public static Icon CreateNormalIcon()
    {
        try
        {
            using var stream = typeof(AppIcons).Assembly.GetManifestResourceStream("PrintDrop.app.ico");
            if (stream is not null)
            {
                using var icon = new Icon(stream, 48, 48);
                return (Icon)icon.Clone();
            }
        }
        catch
        {
            // Fall back to programmatic rendering below if embedded icon cannot be loaded.
        }

        return CreateFallbackIcon(isWarning: false);
    }

    public static Icon CreateWarningIcon()
    {
        try
        {
            using var stream = typeof(AppIcons).Assembly.GetManifestResourceStream("PrintDrop.icon.png");
            if (stream is not null)
            {
                using var src = Image.FromStream(stream);
                using var bmp = new Bitmap(48, 48);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.Clear(Color.Transparent);
                    g.DrawImage(src, 0, 0, 48, 48);
                    DrawWarningBadge(g, 26, 26, 20);
                }

                return CreateIconFromBitmap(bmp);
            }
        }
        catch
        {
            // Fall back to programmatic rendering below if embedded asset cannot be loaded.
        }

        return CreateFallbackIcon(isWarning: true);
    }

    private static Icon CreateFallbackIcon(bool isWarning)
    {
        using var bmp = new Bitmap(48, 48);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var pageBrush = new SolidBrush(Color.FromArgb(250, 252, 255));
            using var borderPen = new Pen(Color.FromArgb(24, 90, 157), 2.5f);
            var pageRect = new Rectangle(6, 4, 33, 40);
            g.FillRectangle(pageBrush, pageRect);
            g.DrawRectangle(borderPen, pageRect);

            using var bannerBrush = new SolidBrush(Color.FromArgb(22, 118, 210));
            g.FillRectangle(bannerBrush, 8, 9, 29, 13);

            using var font = new Font("Segoe UI", 9f, FontStyle.Bold, GraphicsUnit.Point);
            using var whiteBrush = new SolidBrush(Color.White);
            g.DrawString("PDF", font, whiteBrush, 9.5f, 8.5f);

            if (isWarning)
                DrawWarningBadge(g, 26, 26, 20);
        }

        return CreateIconFromBitmap(bmp);
    }

    private static void DrawWarningBadge(Graphics g, int x, int y, int diameter)
    {
        using var warnBrush = new SolidBrush(Color.FromArgb(230, 126, 34));
        using var warnBorder = new Pen(Color.White, 2f);
        using var whiteBrush = new SolidBrush(Color.White);
        using var bangFont = new Font("Segoe UI", diameter * 0.56f, FontStyle.Bold, GraphicsUnit.Point);
        using var format = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center
        };

        g.FillEllipse(warnBrush, x, y, diameter, diameter);
        g.DrawEllipse(warnBorder, x, y, diameter, diameter);
        g.DrawString("!", bangFont, whiteBrush, new RectangleF(x, y + 0.5f, diameter, diameter), format);
    }

    private static Icon CreateIconFromBitmap(Bitmap bmp)
    {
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
