using System.Drawing;
using System.Drawing.Printing;
using System.Globalization;

namespace SpikeRunner;

public static class Send
{
    public static void Run(Dictionary<string, string> a)
    {
        var printer = Program.A(a, "printer", "PDF-Saver-Spike");
        int pages = int.Parse(Program.A(a, "pages", "1"), CultureInfo.InvariantCulture);
        var content = Program.A(a, "content", "text");
        var landscape = a.ContainsKey("landscape");

        using var doc = new PrintDocument();
        doc.PrinterSettings.PrinterName = printer;
        doc.DocumentName = $"PDFSaver-Spike-{content}-{pages}p{(landscape ? "-L" : "")}";
        if (landscape) doc.DefaultPageSettings.Landscape = true;
        int done = 0;
        var rnd = new Random(42);

        doc.PrintPage += (_, e) =>
        {
            done++;
            var g = e.Graphics!;
            float y = 40;
            using var font = new Font("Microsoft JhengHei", 20);
            g.DrawString($"PDFSaver SPIKE page {done}/{pages} content={content} " +
                         $"rand={rnd.Next(100000)} 中文測試 壹貳參肆", font, Brushes.Black, 40, y);
            y += 60;
            if (content is "image" or "cjk")
            {
                for (int i = 0; i < 30; i++)
                    g.FillRectangle(Brushes.Navy, rnd.Next(50, 400), (int)y + rnd.Next(300),
                        rnd.Next(10, 80), rnd.Next(10, 80));
                if (content == "cjk")
                {
                    using var big = new Font("Microsoft JhengHei", 48);
                    g.DrawString("繁中使用日語漢字測試", big, Brushes.DarkRed, 40, (int)y + 100);
                }
            }
            e.HasMorePages = done < pages;
        };

        Program.Log($"SEND printer={printer} doc={doc.DocumentName} pages={pages} content={content} landscape={landscape}");
        doc.Print();
        Program.Log($"SEND-DONE pages-sent={done}");
    }
}
