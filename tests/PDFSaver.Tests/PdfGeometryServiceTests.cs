using System.Globalization;
using System.Text;
using PDFSaver.Core.Models;
using PDFSaver.Core.Processing;
using PDFSaver.Tests.Helpers;
using UglyToad.PdfPig;
using Xunit;

namespace PDFSaver.Tests;

public sealed class PdfGeometryServiceTests
{
    [Fact]
    public void NeedsTransformIsFalseForStandardPaperWithZeroOffset()
    {
        var profile = PrintProfile.CreateDefault();
        Assert.False(PdfGeometryService.NeedsTransform(profile));

        profile.IppDefaults.PaperPreset = "Letter";
        profile.Layout.OffsetXMm = 0;
        profile.Layout.OffsetYMm = 0;
        Assert.False(PdfGeometryService.NeedsTransform(profile));

        profile.Layout.OffsetXMm = 1.5;
        Assert.True(PdfGeometryService.NeedsTransform(profile));

        profile.Layout.OffsetXMm = 0;
        profile.IppDefaults.PaperPreset = PaperPresets.CustomName;
        Assert.True(PdfGeometryService.NeedsTransform(profile));
    }

    [Fact]
    public void CustomSizePreserveModeKeepsOneToOneScaleAndAppliesOffset()
    {
        using var scope = new TempTestScope();
        var srcPath = Path.Combine(scope.RootDir, "src.pdf");
        var dstPath = Path.Combine(scope.RootDir, "dst_preserve.pdf");
        File.WriteAllBytes(srcPath, TestPdfFactory.CreateValidPdfBytes(pageCount: 2, textPrefix: "Check"));

        // Source is A4 (595.28 x 841.89 pt), text baseline starts at (72, 720) -> 121.89 pt below top edge.
        // Target Custom = 100 x 150 mm, preserve (1:1 top-left align), Offset X = +10mm (right), Y = +5mm (down).
        var profile = PrintProfile.CreateDefault(scope.OutputDir);
        profile.IppDefaults.PaperPreset = PaperPresets.CustomName;
        profile.IppDefaults.CustomWidthMm = 100.0;
        profile.IppDefaults.CustomHeightMm = 150.0;
        profile.Layout.ResizeMode = PageLayoutOptions.ResizeModePreserve;
        profile.Layout.OffsetXMm = 10.0;
        profile.Layout.OffsetYMm = 5.0;

        PdfGeometryService.TransformToFile(srcPath, dstPath, profile);

        double expectedW = 100.0 * PdfGeometryService.PointsPerMm;
        double expectedH = 150.0 * PdfGeometryService.PointsPerMm;
        double expectedDx = 10.0 * PdfGeometryService.PointsPerMm;
        double expectedDy = -5.0 * PdfGeometryService.PointsPerMm;

        using var outDoc = PdfDocument.Open(dstPath);
        Assert.Equal(2, outDoc.NumberOfPages);

        var p1 = outDoc.GetPage(1);
        Assert.Equal(expectedW, p1.Width, precision: 2);
        Assert.Equal(expectedH, p1.Height, precision: 2);
        Assert.Equal(0, p1.Rotation.Value);
        Assert.StartsWith("Check Page 1", p1.Text);

        var firstLetter = p1.Letters[0];
        Assert.Equal(72.0 + expectedDx, firstLetter.StartBaseLine.X, precision: 1);
        double expectedY = 720.0 + (expectedH - 841.89) + expectedDy;
        Assert.Equal(expectedY, firstLetter.StartBaseLine.Y, precision: 1);
    }

    [Fact]
    public void CustomSizeFitModeScalesProportionallyCentersAndAppliesOffset()
    {
        using var scope = new TempTestScope();
        var srcPath = Path.Combine(scope.RootDir, "src_fit.pdf");
        var dstPath = Path.Combine(scope.RootDir, "dst_fit.pdf");
        File.WriteAllBytes(srcPath, TestPdfFactory.CreateValidPdfBytes(pageCount: 1, textPrefix: "Label"));

        // Half of A4 (595.28 x 841.89 pt) -> exact 0.5x scale, centered with zero extra padding.
        double halfWidthMm = (595.28 / 2.0) / PdfGeometryService.PointsPerMm;
        double halfHeightMm = (841.89 / 2.0) / PdfGeometryService.PointsPerMm;

        var profile = PrintProfile.CreateDefault(scope.OutputDir);
        profile.IppDefaults.PaperPreset = PaperPresets.CustomName;
        profile.IppDefaults.CustomWidthMm = halfWidthMm;
        profile.IppDefaults.CustomHeightMm = halfHeightMm;
        profile.Layout.ResizeMode = PageLayoutOptions.ResizeModeFit;
        profile.Layout.OffsetXMm = -4.0; // left 4mm
        profile.Layout.OffsetYMm = -6.0; // up 6mm -> +6mm in PDF user space

        PdfGeometryService.TransformToFile(srcPath, dstPath, profile);

        using var outDoc = PdfDocument.Open(dstPath);
        var p1 = outDoc.GetPage(1);
        Assert.Equal(595.28 / 2.0, p1.Width, precision: 2);
        Assert.Equal(841.89 / 2.0, p1.Height, precision: 2);

        double dx = -4.0 * PdfGeometryService.PointsPerMm;
        double pdfDy = 6.0 * PdfGeometryService.PointsPerMm;
        var firstLetter = p1.Letters[0];
        Assert.Equal(72.0 * 0.5 + dx, firstLetter.StartBaseLine.X, precision: 1);
        Assert.Equal(720.0 * 0.5 + pdfDy, firstLetter.StartBaseLine.Y, precision: 1);
    }

    [Fact]
    public void StandardPresetWithOffsetKeepsSourceDimensionsAndShiftsContent()
    {
        using var scope = new TempTestScope();
        var srcPath = Path.Combine(scope.RootDir, "src_offset.pdf");
        var dstPath = Path.Combine(scope.RootDir, "dst_offset.pdf");
        File.WriteAllBytes(srcPath, TestPdfFactory.CreateValidPdfBytes(pageCount: 1, textPrefix: "Shift"));

        var profile = PrintProfile.CreateDefault(scope.OutputDir);
        profile.IppDefaults.PaperPreset = "A4";
        profile.Layout.OffsetXMm = 12.0;
        profile.Layout.OffsetYMm = 8.0;

        PdfGeometryService.TransformToFile(srcPath, dstPath, profile);

        using var outDoc = PdfDocument.Open(dstPath);
        var p1 = outDoc.GetPage(1);
        Assert.Equal(595.28, p1.Width, precision: 2);
        Assert.Equal(841.89, p1.Height, precision: 2);

        var firstLetter = p1.Letters[0];
        Assert.Equal(72.0 + 12.0 * PdfGeometryService.PointsPerMm, firstLetter.StartBaseLine.X, precision: 1);
        Assert.Equal(720.0 - 8.0 * PdfGeometryService.PointsPerMm, firstLetter.StartBaseLine.Y, precision: 1);
    }

    [Fact]
    public void HandlesRotatedSourcePageCleanlyIntoCustomPage()
    {
        using var scope = new TempTestScope();
        var srcPath = Path.Combine(scope.RootDir, "rotated90.pdf");
        var dstPath = Path.Combine(scope.RootDir, "rotated90_out.pdf");
        File.WriteAllBytes(srcPath, CreateRotated90PdfBytes());

        var profile = PrintProfile.CreateDefault(scope.OutputDir);
        profile.IppDefaults.PaperPreset = PaperPresets.CustomName;
        profile.IppDefaults.CustomWidthMm = 120.0;
        profile.IppDefaults.CustomHeightMm = 160.0;
        profile.Layout.ResizeMode = PageLayoutOptions.ResizeModeFit;
        profile.Layout.OffsetXMm = 3.0;
        profile.Layout.OffsetYMm = 2.0;

        PdfGeometryService.TransformToFile(srcPath, dstPath, profile);

        using var outDoc = PdfDocument.Open(dstPath);
        var p1 = outDoc.GetPage(1);
        Assert.Equal(120.0 * PdfGeometryService.PointsPerMm, p1.Width, precision: 2);
        Assert.Equal(160.0 * PdfGeometryService.PointsPerMm, p1.Height, precision: 2);
        Assert.Equal(0, p1.Rotation.Value);
        Assert.Contains("Rotated90", p1.Text);
    }

    [Fact]
    public void OutputServicePreservesExactBytesWhenNoTransformNeededAndTransformsWhenNeeded()
    {
        using var scope = new TempTestScope();
        var rawBytes = TestPdfFactory.CreateValidPdfBytes(1, "Pipeline");
        var srcPath = Path.Combine(scope.RootDir, "in.pdf");
        File.WriteAllBytes(srcPath, rawBytes);

        // 1. Standard A4, 0 offset -> exact original bytes copied
        var untouchedProfile = PrintProfile.CreateDefault(scope.OutputDir);
        var resRaw = scope.OutputService.SavePdf(srcPath, untouchedProfile, new NamingContext(
            DateTimeOffset.Now, 1, "Raw", "u", untouchedProfile.Name, 1));
        Assert.True(resRaw.Success);
        Assert.Equal(rawBytes, File.ReadAllBytes(resRaw.FinalPath!));

        // 2. Custom size -> transformed on save
        var customProfile = PrintProfile.CreateDefault(scope.OutputDir);
        customProfile.IppDefaults.PaperPreset = PaperPresets.CustomName;
        customProfile.IppDefaults.CustomWidthMm = 90.0;
        customProfile.IppDefaults.CustomHeightMm = 60.0;
        var resCustom = scope.OutputService.SavePdf(srcPath, customProfile, new NamingContext(
            DateTimeOffset.Now, 2, "Custom", "u", customProfile.Name, 1));
        Assert.True(resCustom.Success);

        using var outDoc = PdfDocument.Open(resCustom.FinalPath!);
        Assert.Equal(90.0 * PdfGeometryService.PointsPerMm, outDoc.GetPage(1).Width, precision: 2);
        Assert.Equal(60.0 * PdfGeometryService.PointsPerMm, outDoc.GetPage(1).Height, precision: 2);
    }

    private static byte[] CreateRotated90PdfBytes()
    {
        const string stream = "BT /F1 16 Tf 100 400 Td (Rotated90) Tj ET";
        var objects = new[]
        {
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n",
            "2 0 obj\n<< /Type /Pages /Kids [4 0 R] /Count 1 >>\nendobj\n",
            "3 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n",
            "4 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 800 500] /Rotate 90 /Resources << /Font << /F1 3 0 R >> >> /Contents 5 0 R >>\nendobj\n",
            $"5 0 obj\n<< /Length {Encoding.ASCII.GetByteCount(stream)} >>\nstream\n{stream}\nendstream\nendobj\n"
        };

        using var ms = new MemoryStream();
        void W(string s)
        {
            var b = Encoding.ASCII.GetBytes(s);
            ms.Write(b, 0, b.Length);
        }

        W("%PDF-1.4\n");
        var offsets = new List<long> { 0 };
        foreach (var o in objects)
        {
            offsets.Add(ms.Position);
            W(o);
        }

        long xref = ms.Position;
        W($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        for (int i = 1; i < offsets.Count; i++)
            W($"{offsets[i].ToString("D10", CultureInfo.InvariantCulture)} 00000 n \n");
        W($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref.ToString(CultureInfo.InvariantCulture)}\n%%EOF\n");
        return ms.ToArray();
    }
}
