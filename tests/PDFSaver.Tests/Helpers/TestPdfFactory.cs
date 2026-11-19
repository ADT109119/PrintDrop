using System.Globalization;
using System.Text;
using PDFSaver.Core.Models;
using PDFSaver.Core.Pipeline;
using PDFSaver.Core.Processing;
using PDFSaver.Core.Storage;

namespace PDFSaver.Tests.Helpers;

public static class TestPdfFactory
{
    /// <summary>
    /// Builds a minimal, structurally valid PDF 1.4 byte array with the requested page count.
    /// </summary>
    public static byte[] CreateValidPdfBytes(int pageCount = 1, string textPrefix = "PDFSaver Test")
    {
        if (pageCount < 1) throw new ArgumentOutOfRangeException(nameof(pageCount));

        // Object layout:
        // 1: Catalog
        // 2: Pages
        // 3: Font (Helvetica)
        // For each page i in 0..pageCount-1:
        //   4 + 2*i: Page object
        //   5 + 2*i: Content stream object
        var objects = new List<string>();
        var kidRefs = string.Join(" ", Enumerable.Range(0, pageCount).Select(i => $"{4 + 2 * i} 0 R"));

        objects.Add("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        objects.Add($"2 0 obj\n<< /Type /Pages /Kids [{kidRefs}] /Count {pageCount} >>\nendobj\n");
        objects.Add("3 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");

        for (int i = 0; i < pageCount; i++)
        {
            int pageObj = 4 + 2 * i;
            int contentObj = 5 + 2 * i;
            string streamBody = $"BT /F1 18 Tf 72 720 Td ({textPrefix} Page {i + 1}) Tj ET";
            objects.Add(
                $"{pageObj} 0 obj\n" +
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595.28 841.89] " +
                $"/Resources << /Font << /F1 3 0 R >> >> /Contents {contentObj} 0 R >>\n" +
                $"endobj\n");
            objects.Add(
                $"{contentObj} 0 obj\n" +
                $"<< /Length {Encoding.ASCII.GetByteCount(streamBody)} >>\n" +
                $"stream\n{streamBody}\nendstream\nendobj\n");
        }

        using var ms = new MemoryStream();
        void WriteAscii(string s)
        {
            var b = Encoding.ASCII.GetBytes(s);
            ms.Write(b, 0, b.Length);
        }

        WriteAscii("%PDF-1.4\n");
        var offsets = new List<long> { 0 };
        foreach (var obj in objects)
        {
            offsets.Add(ms.Position);
            WriteAscii(obj);
        }

        long xrefStart = ms.Position;
        WriteAscii($"xref\n0 {objects.Count + 1}\n");
        WriteAscii("0000000000 65535 f \n");
        for (int i = 1; i < offsets.Count; i++)
            WriteAscii($"{offsets[i].ToString("D10", CultureInfo.InvariantCulture)} 00000 n \n");

        WriteAscii(
            $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\n" +
            $"startxref\n{xrefStart.ToString(CultureInfo.InvariantCulture)}\n%%EOF\n");

        return ms.ToArray();
    }
}

public sealed class TempTestScope : IDisposable
{
    public string RootDir { get; }
    public string OutputDir { get; }
    public AppPaths Paths { get; }
    public ConfigStore ConfigStore { get; }
    public ProfileManager ProfileManager { get; }
    public HistoryStore HistoryStore { get; }
    public PdfValidator Validator { get; }
    public OutputService OutputService { get; }
    public RetentionService RetentionService { get; }
    public JobPipeline Pipeline { get; }
    public StartupRecovery Recovery { get; }

    public TempTestScope(IFileDeleter? deleter = null)
    {
        RootDir = Path.Combine(Path.GetTempPath(), "PDFSaverTests_" + Guid.NewGuid().ToString("N"));
        OutputDir = Path.Combine(RootDir, "output");
        Directory.CreateDirectory(OutputDir);

        Paths = new AppPaths(
            configRootOverride: Path.Combine(RootDir, "appdata"),
            workRootOverride: Path.Combine(RootDir, "programdata"),
            installRootOverride: Path.Combine(RootDir, "programfiles"));
        Paths.EnsureDirectories();

        ConfigStore = new ConfigStore(Paths);
        ProfileManager = new ProfileManager(ConfigStore);
        var active = ProfileManager.GetActiveProfileSnapshot();
        active.Output.Folder = OutputDir;
        ProfileManager.UpsertProfile(active);

        HistoryStore = new HistoryStore(Paths.HistoryDbPath);
        Validator = new PdfValidator();
        OutputService = new OutputService();
        RetentionService = new RetentionService(HistoryStore, deleter ?? new DeleteDirectFileDeleter());
        Pipeline = new JobPipeline(Paths, HistoryStore, Validator, OutputService, RetentionService);
        Recovery = new StartupRecovery(Paths, ProfileManager, HistoryStore, RetentionService, Pipeline);
    }

    public void Dispose()
    {
        Pipeline.DisposeAsync().AsTask().GetAwaiter().GetResult();
        if (Directory.Exists(RootDir))
        {
            try { Directory.Delete(RootDir, recursive: true); } catch { }
        }
    }

    private sealed class DeleteDirectFileDeleter : IFileDeleter
    {
        public bool Delete(string path, bool recycle)
        {
            if (File.Exists(path))
                File.Delete(path);
            return true;
        }
    }
}
