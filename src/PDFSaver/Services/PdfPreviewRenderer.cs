using System.Drawing;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace PDFSaver.Services;

/// <summary>
/// Thread-safe, zero-file-lock PDF page rasterizer backed by Windows native Windows.Data.Pdf (Direct2D).
/// Runs WinRT calls on MTA worker threads and disposes without blocking the UI STA thread.
/// </summary>
public sealed class PdfPreviewRenderer : IDisposable
{
    public const int MaxRenderDimensionPx = 3500;
    private const long InMemoryCopyLimitBytes = 32L * 1024 * 1024;
    private const double DipToMm = 25.4 / 96.0;

    private readonly Stream _backingStream;
    private readonly IRandomAccessStream _winrtStream;
    private readonly PdfDocument _document;
    private readonly SemaphoreSlim _renderLock = new(1, 1);
    private readonly object _disposeGate = new();
    private bool _disposed;
    private bool _isRendering;
    private bool _resourcesReleased;

    public int PageCount { get; }
    public IReadOnlyList<SizeF> PageSizesDip { get; }

    private PdfPreviewRenderer(
        Stream backingStream,
        IRandomAccessStream winrtStream,
        PdfDocument document,
        IReadOnlyList<SizeF> pageSizesDip)
    {
        _backingStream = backingStream;
        _winrtStream = winrtStream;
        _document = document;
        PageSizesDip = pageSizesDip;
        PageCount = pageSizesDip.Count;
    }

    public static async Task<PdfPreviewRenderer> OpenAsync(string filePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            throw new FileNotFoundException("找不到指定的 PDF 檔案。", filePath);

        return await Task.Run(async () =>
        {
            Stream backingStream;
            await using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (fs.Length <= InMemoryCopyLimitBytes)
                {
                    var ms = new MemoryStream((int)Math.Max(1024, fs.Length));
                    await fs.CopyToAsync(ms, ct).ConfigureAwait(false);
                    ms.Position = 0;
                    backingStream = ms;
                }
                else
                {
                    backingStream = new FileStream(
                        filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                }
            }

            IRandomAccessStream? winrtStream = null;
            try
            {
                winrtStream = backingStream.AsRandomAccessStream();
                var doc = await PdfDocument.LoadFromStreamAsync(winrtStream).AsTask(ct).ConfigureAwait(false);
                if (doc.IsPasswordProtected && doc.PageCount == 0)
                    throw new InvalidOperationException("此 PDF 受密碼保護，無法於內建預覽檢視。");

                var sizes = new List<SizeF>((int)doc.PageCount);
                for (uint i = 0; i < doc.PageCount; i++)
                {
                    using var page = doc.GetPage(i);
                    sizes.Add(new SizeF((float)page.Size.Width, (float)page.Size.Height));
                }

                if (sizes.Count == 0)
                    throw new InvalidDataException("PDF 未包含任何頁面。");

                return new PdfPreviewRenderer(backingStream, winrtStream, doc, sizes);
            }
            catch
            {
                winrtStream?.Dispose();
                backingStream.Dispose();
                throw;
            }
        }, ct).ConfigureAwait(false);
    }

    public SizeF GetVisualPageSizeDip(int pageIndex, int rotationDegrees)
    {
        if ((uint)pageIndex >= (uint)PageCount)
            throw new ArgumentOutOfRangeException(nameof(pageIndex));

        var raw = PageSizesDip[pageIndex];
        int rot = NormalizeRotation(rotationDegrees);
        return rot is 90 or 270 ? new SizeF(raw.Height, raw.Width) : raw;
    }

    public (double WidthMm, double HeightMm) GetPageSizeMm(int pageIndex, int rotationDegrees)
    {
        var dip = GetVisualPageSizeDip(pageIndex, rotationDegrees);
        return (dip.Width * DipToMm, dip.Height * DipToMm);
    }

    public async Task<Bitmap> RenderPageAsync(
        int pageIndex,
        int targetVisualWidthPx,
        int targetVisualHeightPx,
        int rotationDegrees,
        CancellationToken ct = default)
    {
        if ((uint)pageIndex >= (uint)PageCount)
            throw new ArgumentOutOfRangeException(nameof(pageIndex));

        int rot = NormalizeRotation(rotationDegrees);
        int reqW = Math.Max(1, targetVisualWidthPx);
        int reqH = Math.Max(1, targetVisualHeightPx);

        int longest = Math.Max(reqW, reqH);
        if (longest > MaxRenderDimensionPx)
        {
            double down = MaxRenderDimensionPx / (double)longest;
            reqW = Math.Max(1, (int)Math.Round(reqW * down));
            reqH = Math.Max(1, (int)Math.Round(reqH * down));
        }

        uint destW = (uint)(rot is 90 or 270 ? reqH : reqW);
        uint destH = (uint)(rot is 90 or 270 ? reqW : reqH);

        return await Task.Run(async () =>
        {
            await _renderLock.WaitAsync(ct).ConfigureAwait(false);
            lock (_disposeGate)
            {
                if (_disposed)
                {
                    _renderLock.Release();
                    throw new ObjectDisposedException(nameof(PdfPreviewRenderer));
                }
                _isRendering = true;
            }

            try
            {
                ct.ThrowIfCancellationRequested();

                using var page = _document.GetPage((uint)pageIndex);
                var options = new PdfPageRenderOptions
                {
                    DestinationWidth = destW,
                    DestinationHeight = destH,
                    BackgroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255),
                    BitmapEncoderId = BitmapEncoder.BmpEncoderId,
                };

                using var ms = new MemoryStream();
                using var ras = ms.AsRandomAccessStream();
                await page.RenderToStreamAsync(ras, options).AsTask(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();

                ms.Position = 0;
                using var decoded = new Bitmap(ms);
                var owned = decoded.Clone(
                    new Rectangle(0, 0, decoded.Width, decoded.Height),
                    decoded.PixelFormat);

                switch (rot)
                {
                    case 90:
                        owned.RotateFlip(RotateFlipType.Rotate90FlipNone);
                        break;
                    case 180:
                        owned.RotateFlip(RotateFlipType.Rotate180FlipNone);
                        break;
                    case 270:
                        owned.RotateFlip(RotateFlipType.Rotate270FlipNone);
                        break;
                }
                return owned;
            }
            finally
            {
                bool cleanupNow;
                lock (_disposeGate)
                {
                    _isRendering = false;
                    cleanupNow = _disposed;
                }
                _renderLock.Release();
                if (cleanupNow)
                    ReleaseResources();
            }
        }, ct).ConfigureAwait(false);
    }

    public static int NormalizeRotation(int degrees)
    {
        int norm = ((degrees % 360) + 360) % 360;
        return norm switch
        {
            90 or 180 or 270 => norm,
            _ => 0
        };
    }

    public void Dispose()
    {
        bool cleanupNow;
        lock (_disposeGate)
        {
            if (_disposed) return;
            _disposed = true;
            cleanupNow = !_isRendering;
        }
        if (cleanupNow)
            ReleaseResources();
    }

    private void ReleaseResources()
    {
        lock (_disposeGate)
        {
            if (_resourcesReleased) return;
            _resourcesReleased = true;
        }

        try { _winrtStream.Dispose(); } catch { }
        try { _backingStream.Dispose(); } catch { }
        try { _renderLock.Dispose(); } catch { }
    }
}
