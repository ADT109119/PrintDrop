using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Graphics.Operations;
using UglyToad.PdfPig.Graphics.Operations.ClippingPaths;
using UglyToad.PdfPig.Graphics.Operations.PathConstruction;
using UglyToad.PdfPig.Graphics.Operations.PathPainting;
using UglyToad.PdfPig.Graphics.Operations.SpecialGraphicsState;
using UglyToad.PdfPig.Tokens;
using UglyToad.PdfPig.Writer;
using PDFSaver.Core.Models;

namespace PDFSaver.Core.Processing;

/// <summary>
/// Rewrites PDF page geometry (Custom dimensions, 1:1 preserve vs fit-to-page scaling, and X/Y offsets in mm)
/// using PdfPig without rasterization or external executables.
/// </summary>
public static class PdfGeometryService
{
    public const double PointsPerMm = 72.0 / 25.4;

    public static bool NeedsTransform(PrintProfile profile)
    {
        if (PaperPresets.IsCustom(profile.IppDefaults?.PaperPreset))
            return true;

        var layout = profile.Layout;
        if (layout == null)
            return false;

        return Math.Abs(layout.OffsetXMm) > 1e-4 || Math.Abs(layout.OffsetYMm) > 1e-4;
    }

    public static void TransformToFile(string sourcePdfPath, string destinationPdfPath, PrintProfile profile)
    {
        using var srcDoc = PdfDocument.Open(sourcePdfPath);
        if (srcDoc.NumberOfPages < 1)
            throw new InvalidDataException("Cannot transform PDF with zero pages.");

        bool isCustom = PaperPresets.IsCustom(profile.IppDefaults?.PaperPreset);
        double customW = isCustom
            ? PaperPresets.ClampMm(profile.IppDefaults!.CustomWidthMm, 210.0) * PointsPerMm
            : 0;
        double customH = isCustom
            ? PaperPresets.ClampMm(profile.IppDefaults!.CustomHeightMm, 297.0) * PointsPerMm
            : 0;

        bool fitMode = isCustom && string.Equals(
            profile.Layout?.ResizeMode,
            PageLayoutOptions.ResizeModeFit,
            StringComparison.OrdinalIgnoreCase);

        double dx = (profile.Layout?.OffsetXMm ?? 0.0) * PointsPerMm;
        double pdfDy = -((profile.Layout?.OffsetYMm ?? 0.0) * PointsPerMm);

        var targetSizes = new List<(double Width, double Height)>(srcDoc.NumberOfPages);
        var tokenWriter = new PageBoxOverrideTokenWriter(targetSizes);

        using var outStream = File.Create(destinationPdfPath);
        using var builder = new PdfDocumentBuilder(
            outStream,
            disposeStream: false,
            PdfWriterType.Default,
            version: 1.7,
            tokenWriter: tokenWriter);

        CopyDocumentInfo(srcDoc, builder);

        for (int pageNum = 1; pageNum <= srcDoc.NumberOfPages; pageNum++)
        {
            var srcPage = srcDoc.GetPage(pageNum);
            var crop = srcPage.CropBox.Bounds;
            var media = srcPage.MediaBox.Bounds;
            double bx0 = crop.BottomLeft.X;
            double by0 = crop.BottomLeft.Y;
            double boxW = crop.Width;
            double boxH = crop.Height;

            double visW = srcPage.Width;
            double visH = srcPage.Height;
            double targetW = isCustom ? customW : visW;
            double targetH = isCustom ? customH : visH;
            targetSizes.Add((targetW, targetH));

            double scale = fitMode && visW > 0 && visH > 0
                ? Math.Min(targetW / visW, targetH / visH)
                : 1.0;

            double drawW = visW * scale;
            double drawH = visH * scale;
            double originX = fitMode ? (targetW - drawW) / 2.0 + dx : dx;
            double originY = fitMode ? (targetH - drawH) / 2.0 + pdfDy : (targetH - visH) + pdfDy;

            int rot = ((srcPage.Rotation.Value % 360) + 360) % 360;
            double[] cm = BuildTransformMatrix(rot, scale, bx0, by0, boxW, boxH, originX, originY);

            var pageBuilder = builder.AddPage(srcDoc, pageNum);
            pageBuilder.PageSize = new PdfRectangle(0, 0, targetW, targetH);

            pageBuilder.SelectContentStream(0);
            pageBuilder.NewContentStreamBefore();
            pageBuilder.CurrentStream.Operations.Add(Push.Value);
            pageBuilder.CurrentStream.Operations.Add(new ModifyCurrentTransformationMatrix(cm));

            if (Math.Abs(crop.BottomLeft.X - media.BottomLeft.X) > 0.01 ||
                Math.Abs(crop.BottomLeft.Y - media.BottomLeft.Y) > 0.01 ||
                Math.Abs(crop.Width - media.Width) > 0.01 ||
                Math.Abs(crop.Height - media.Height) > 0.01)
            {
                pageBuilder.CurrentStream.Operations.Add(new AppendRectangle(bx0, by0, boxW, boxH));
                pageBuilder.CurrentStream.Operations.Add(ModifyClippingByNonZeroWindingIntersect.Value);
                pageBuilder.CurrentStream.Operations.Add(EndPath.Value);
            }

            pageBuilder.SelectContentStream(pageBuilder.ContentStreams.Count - 1);
            pageBuilder.NewContentStreamAfter();
            pageBuilder.CurrentStream.Operations.Add(Pop.Value);
        }
    }

    private static double[] BuildTransformMatrix(
        int rotDegrees,
        double scale,
        double bx0,
        double by0,
        double boxW,
        double boxH,
        double originX,
        double originY)
    {
        return rotDegrees switch
        {
            90 => new[]
            {
                0.0,
                -scale,
                scale,
                0.0,
                originX - scale * by0,
                originY + scale * (boxW + bx0)
            },
            180 => new[]
            {
                -scale,
                0.0,
                0.0,
                -scale,
                originX + scale * (boxW + bx0),
                originY + scale * (boxH + by0)
            },
            270 => new[]
            {
                0.0,
                scale,
                -scale,
                0.0,
                originX + scale * (boxH + by0),
                originY - scale * bx0
            },
            _ => new[]
            {
                scale,
                0.0,
                0.0,
                scale,
                originX - scale * bx0,
                originY - scale * by0
            }
        };
    }

    private static void CopyDocumentInfo(PdfDocument src, PdfDocumentBuilder dst)
    {
        var info = src.Information;
        if (info == null) return;
        if (!string.IsNullOrEmpty(info.Title)) dst.DocumentInformation.Title = info.Title;
        if (!string.IsNullOrEmpty(info.Author)) dst.DocumentInformation.Author = info.Author;
        if (!string.IsNullOrEmpty(info.Subject)) dst.DocumentInformation.Subject = info.Subject;
        if (!string.IsNullOrEmpty(info.Keywords)) dst.DocumentInformation.Keywords = info.Keywords;
        if (!string.IsNullOrEmpty(info.Creator)) dst.DocumentInformation.Creator = info.Creator;
        if (!string.IsNullOrEmpty(info.Producer)) dst.DocumentInformation.Producer = info.Producer;
    }

    private sealed class PageBoxOverrideTokenWriter : ITokenWriter
    {
        private readonly TokenWriter _inner = new();
        private readonly IReadOnlyList<(double Width, double Height)> _pageSizes;
        private int _pageIndex;

        public PageBoxOverrideTokenWriter(IReadOnlyList<(double Width, double Height)> pageSizes)
        {
            _pageSizes = pageSizes;
        }

        public bool WritingPageContents
        {
            get => _inner.WritingPageContents;
            set => _inner.WritingPageContents = value;
        }

        public void WriteToken(IToken token, Stream outputStream)
        {
            if (token is ObjectToken obj &&
                obj.Data is DictionaryToken dict &&
                dict.TryGet(NameToken.Type, out var typeTok) &&
                typeTok is NameToken typeName &&
                typeName == NameToken.Page &&
                dict.ContainsKey(NameToken.Parent) &&
                dict.ContainsKey(NameToken.Contents) &&
                dict.ContainsKey(NameToken.ProcSet) &&
                _pageIndex < _pageSizes.Count)
            {
                var (w, h) = _pageSizes[_pageIndex++];
                var rewritten = RewritePageDictionary(dict, w, h);
                _inner.WriteToken(new ObjectToken(obj.Position, obj.Number, rewritten), outputStream);
                return;
            }

            _inner.WriteToken(token, outputStream);
        }

        public void WriteObject(long objectNumber, int generation, byte[] data, Stream outputStream)
            => _inner.WriteObject(objectNumber, generation, data, outputStream);

        public void WriteCrossReferenceTable(
            IReadOnlyDictionary<IndirectReference, long> objectOffsets,
            IndirectReference catalogToken,
            Stream outputStream,
            IndirectReference? documentInformationReference,
            long? prevTableLocation)
            => _inner.WriteCrossReferenceTable(objectOffsets, catalogToken, outputStream, documentInformationReference, prevTableLocation);

        private static DictionaryToken RewritePageDictionary(DictionaryToken source, double width, double height)
        {
            var data = new Dictionary<NameToken, IToken>(source.Data.Count);
            foreach (var kv in source.Data)
            {
                if (kv.Key == NameToken.MediaBox.Data ||
                    kv.Key == NameToken.CropBox.Data ||
                    kv.Key == NameToken.Rotate.Data ||
                    kv.Key == "TrimBox" ||
                    kv.Key == "BleedBox" ||
                    kv.Key == "ArtBox")
                {
                    continue;
                }
                data[NameToken.Create(kv.Key)] = kv.Value;
            }

            data[NameToken.MediaBox] = new ArrayToken(new IToken[]
            {
                new NumericToken(0),
                new NumericToken(0),
                new NumericToken(width),
                new NumericToken(height),
            });

            return new DictionaryToken(data);
        }
    }
}
