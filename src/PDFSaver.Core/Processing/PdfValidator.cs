using PDFSaver.Core.Models;
using UglyToad.PdfPig;

namespace PDFSaver.Core.Processing;

/// <summary>
/// Validates received PDF files using header checks and PdfPig structural parsing.
/// </summary>
public sealed class PdfValidator
{
    public static bool HasPdfMagic(ReadOnlySpan<byte> header)
        => header.Length >= 5
           && header[0] == (byte)'%'
           && header[1] == (byte)'P'
           && header[2] == (byte)'D'
           && header[3] == (byte)'F'
           && header[4] == (byte)'-';

    public PdfValidationResult Validate(string pdfPath)
    {
        if (!File.Exists(pdfPath))
            return new PdfValidationResult(false, 0, 0, "PDF file does not exist.");

        var info = new FileInfo(pdfPath);
        if (info.Length <= 0)
            return new PdfValidationResult(false, 0, 0, "PDF file is empty (0 bytes).");

        Span<byte> magic = stackalloc byte[5];
        using (var fs = File.OpenRead(pdfPath))
        {
            if (fs.Read(magic) < 5 || !HasPdfMagic(magic))
                return new PdfValidationResult(false, 0, info.Length, "File does not begin with %PDF- signature.");
        }

        try
        {
            using var doc = PdfDocument.Open(pdfPath);
            int pages = doc.NumberOfPages;
            if (pages < 1)
                return new PdfValidationResult(false, 0, info.Length, "PDF contains zero pages.");

            return new PdfValidationResult(true, pages, info.Length);
        }
        catch (Exception ex)
        {
            return new PdfValidationResult(false, 0, info.Length, $"PDF parse failed: {ex.Message}");
        }
    }
}
