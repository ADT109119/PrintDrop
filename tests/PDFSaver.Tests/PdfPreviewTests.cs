using System.Drawing;
using System.Windows.Forms;
using PDFSaver.Core.Models;
using PDFSaver.Services;
using PDFSaver.Tests.Helpers;
using PDFSaver.UI;
using Xunit;

namespace PDFSaver.Tests;

[Collection("WinFormsUi")]
public sealed class PdfPreviewTests
{
    private static void RunOnStaThread(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                Application.EnableVisualStyles();
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured != null)
            throw new AggregateException("STA preview test failed", captured);
    }

    private static void PumpUntil(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
    }

    [Fact]
    public async Task PdfPreviewRendererLoadsRendersZoomsRotatesAndDoesNotLockFile()
    {
        using var scope = new TempTestScope();
        var pdfPath = Path.Combine(scope.OutputDir, "sample.pdf");
        await File.WriteAllBytesAsync(pdfPath, TestPdfFactory.CreateValidPdfBytes(pageCount: 3, textPrefix: "ViewerTest"));

        using var renderer = await PdfPreviewRenderer.OpenAsync(pdfPath);
        Assert.Equal(3, renderer.PageCount);

        var (wMm, hMm) = renderer.GetPageSizeMm(0, 0);
        Assert.InRange(wMm, 208.0, 212.0);
        Assert.InRange(hMm, 295.0, 299.0);

        var (rotWMm, rotHMm) = renderer.GetPageSizeMm(0, 90);
        Assert.InRange(rotWMm, 295.0, 299.0);
        Assert.InRange(rotHMm, 208.0, 212.0);

        // Zero OS file lock: deleting while renderer is open must succeed (<= 32MB in-memory load)
        File.Delete(pdfPath);
        Assert.False(File.Exists(pdfPath));

        using var bmp100 = await renderer.RenderPageAsync(0, 595, 842, 0);
        Assert.InRange(bmp100.Width, 590, 1200);
        Assert.Equal(595.0 / 842.0, bmp100.Width / (double)bmp100.Height, precision: 2);

        using var bmp200 = await renderer.RenderPageAsync(1, 1190, 1684, 0);
        Assert.Equal(bmp100.Width * 2.0, bmp200.Width, 2.0);
        Assert.Equal(bmp100.Height * 2.0, bmp200.Height, 2.0);

        using var bmpRot90 = await renderer.RenderPageAsync(2, 842, 595, 90);
        Assert.True(bmpRot90.Width > bmpRot90.Height);
        Assert.Equal(842.0 / 595.0, bmpRot90.Width / (double)bmpRot90.Height, precision: 2);

        // Extremely large target does not fail / keeps sane memory bounds
        using var bmpClamped = await renderer.RenderPageAsync(0, 9000, 12000, 0);
        Assert.True(bmpClamped.Width > 0 && bmpClamped.Height > 0);
    }

    [Fact]
    public void PdfPreviewFormSupportsZoomNavigationRotationAndNoToolbarOverflow()
    {
        using var scope = new TempTestScope();
        var pdfPath = Path.Combine(scope.OutputDir, "viewer_ui.pdf");
        File.WriteAllBytes(pdfPath, TestPdfFactory.CreateValidPdfBytes(pageCount: 3, textPrefix: "UIViewer"));

        RunOnStaThread(() =>
        {
            using var form = new PdfPreviewForm();
            form.Show();
            var loadTask = form.LoadFileAsync(pdfPath, "UIViewer.pdf");
            PumpUntil(() => loadTask.IsCompleted);
            loadTask.GetAwaiter().GetResult();
            Application.DoEvents();

            Assert.Equal(3, form.PageCount);
            Assert.Equal(0, form.CurrentPageIndex);

            // Ensure every toolbar item stays visible (none pushed to overflow chevron) at default 1040x800
            var strip = form.Controls.OfType<ToolStrip>().Single(c => c.GetType() == typeof(ToolStrip));
            foreach (ToolStripItem item in strip.Items)
            {
                Assert.False(item.IsOnOverflow, $"Toolbar item '{item.Text}' overflowed at default PdfPreviewForm size.");
            }

            // Zoom modes & zoom steps
            form.SetCustomZoom(2.0f);
            Assert.Equal(PreviewZoomMode.Custom, form.ZoomMode);
            Assert.Equal(2.0f, form.EffectiveZoom, precision: 2);

            form.ZoomByStep(1.25f);
            Assert.Equal(2.5f, form.EffectiveZoom, precision: 2);

            form.SetZoomMode(PreviewZoomMode.FitWidth);
            Assert.Equal(PreviewZoomMode.FitWidth, form.ZoomMode);
            Assert.True(form.EffectiveZoom > 0.2f);

            // Navigation & Rotation
            form.GoToPage(2);
            Assert.Equal(2, form.CurrentPageIndex);

            form.RotateBy(90);
            Assert.Equal(90, form.RotationDegrees);

            PumpUntil(() => false, timeoutMs: 120);
            form.Close();
        });
    }

    [Fact]
    public void MainWindowQuickPreviewTogglesWithSpaceAndTracksListSelection()
    {
        using var scope = new TempTestScope();
        var pdf1 = Path.Combine(scope.OutputDir, "doc1.pdf");
        var pdf2 = Path.Combine(scope.OutputDir, "doc2.pdf");
        File.WriteAllBytes(pdf1, TestPdfFactory.CreateValidPdfBytes(1, "Doc1"));
        File.WriteAllBytes(pdf2, TestPdfFactory.CreateValidPdfBytes(2, "Doc2"));

        var now = DateTimeOffset.UtcNow;
        scope.HistoryStore.UpsertHistory(new HistoryEntry
        {
            Id = "job-1",
            JobId = "job-1",
            CreatedUtc = now.AddSeconds(-10),
            FileName = "doc1.pdf",
            OutputPath = pdf1,
            FileSizeBytes = new FileInfo(pdf1).Length,
            PageCount = 1,
            DocumentTitle = "Doc 1",
            RequestingUser = "tester",
            ProfileId = "p1",
            ProfileNameDisplay = "Default",
            Status = JobStatus.Saved,
        });
        scope.HistoryStore.UpsertHistory(new HistoryEntry
        {
            Id = "job-2",
            JobId = "job-2",
            CreatedUtc = now,
            FileName = "doc2.pdf",
            OutputPath = pdf2,
            FileSizeBytes = new FileInfo(pdf2).Length,
            PageCount = 2,
            DocumentTitle = "Doc 2",
            RequestingUser = "tester",
            ProfileId = "p1",
            ProfileNameDisplay = "Default",
            Status = JobStatus.Saved,
        });

        RunOnStaThread(() =>
        {
            var runtime = new AppRuntime(scope.Paths);
            try
            {
                using var main = new MainWindow(runtime, () => { });
                main.Show();
                Application.DoEvents();

                var listView = main.Controls.OfType<ListView>().Single();
                Assert.Equal(2, listView.Items.Count);
                listView.Items[0].Selected = true;
                Application.DoEvents();

                // 1. Space toggles preview open for selected doc2.pdf (newest first)
                main.ToggleQuickPreviewSelectedPdf();
                PumpUntil(() => main.IsQuickPreviewOpen);
                Assert.True(main.IsQuickPreviewOpen);

                var preview = Application.OpenForms.OfType<PdfPreviewForm>().Single();
                PumpUntil(() => preview.PageCount == 2);
                Assert.Equal(pdf2, preview.CurrentFilePath);
                Assert.Equal(2, preview.PageCount);

                // 2. Selecting next row live-switches Quick Look preview to doc1.pdf
                listView.Items[0].Selected = false;
                listView.Items[1].Selected = true;
                PumpUntil(() => preview.CurrentFilePath == pdf1 && preview.PageCount == 1);
                Assert.Equal(pdf1, preview.CurrentFilePath);
                Assert.Equal(1, preview.PageCount);

                // 3. Space toggles preview closed
                main.ToggleQuickPreviewSelectedPdf();
                Application.DoEvents();
                Assert.False(main.IsQuickPreviewOpen);
                Assert.Empty(Application.OpenForms.OfType<PdfPreviewForm>());

                main.PrepareForExit();
                main.Close();
            }
            finally
            {
                runtime.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }
}
