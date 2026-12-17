using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using PDFSaver.Core.Ipp;
using PDFSaver.Core.Models;
using PDFSaver.Core.Storage;
using PDFSaver.Tests.Helpers;
using UglyToad.PdfPig;
using Xunit;

namespace PDFSaver.Tests;

public sealed class PipelineIntegrationTests
{
    private static byte[] BuildIppRequest(ushort op, int reqId, IEnumerable<IppAttribute> opAttrs, byte[]? document = null, IEnumerable<IppAttribute>? jobAttrs = null)
    {
        var o = new MemoryStream();
        void W16(ushort v) { o.WriteByte((byte)(v >> 8)); o.WriteByte((byte)v); }
        void W32(int v)
        {
            o.WriteByte((byte)(v >> 24));
            o.WriteByte((byte)(v >> 16));
            o.WriteByte((byte)(v >> 8));
            o.WriteByte((byte)v);
        }

        void WriteGroup(byte tag, IEnumerable<IppAttribute> attrs)
        {
            o.WriteByte(tag);
            string lastName = "";
            foreach (var at in attrs)
            {
                o.WriteByte(at.Tag);
                var nb = (at.Name == lastName && at.Name.Length > 0) ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(at.Name);
                W16((ushort)nb.Length); o.Write(nb);
                W16((ushort)at.Value.Length); o.Write(at.Value);
                lastName = at.Name;
            }
        }

        o.WriteByte(2); o.WriteByte(0);
        W16(op); W32(reqId);
        WriteGroup(IppCodec.GroupOperation, opAttrs);
        if (jobAttrs != null)
            WriteGroup(IppCodec.GroupJob, jobAttrs);
        o.WriteByte(IppCodec.GroupEnd);
        if (document is { Length: > 0 })
            o.Write(document);
        return o.ToArray();
    }

    private static async Task<IppRequest> PostIppAsync(HttpClient http, int port, byte[] payload, string endpointPath = IppListenerService.PrinterEndpointPath)
    {
        using var content = new ByteArrayContent(payload);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/ipp");
        using var resp = await http.PostAsync($"http://127.0.0.1:{port}{endpointPath}", content);
        resp.EnsureSuccessStatusCode();
        var bytes = await resp.Content.ReadAsByteArrayAsync();
        await using var ms = new MemoryStream(bytes);
        return await IppCodec.ReadRequestHeaderAsync(ms, CancellationToken.None);
    }

    [Fact]
    public async Task EndToEndIppFlowSavesNativePdfAndRecordsHistory()
    {
        using var scope = new TempTestScope();
        var doneTcs = new TaskCompletionSource<JobRecord>(TaskCreationOptions.RunContinuationsAsynchronously);
        scope.Pipeline.JobProcessed += r => doneTcs.TrySetResult(r);
        scope.Pipeline.Start();

        await using var listener = new IppListenerService(
            scope.Paths, scope.ProfileManager, scope.HistoryStore, scope.Pipeline.EnqueueAsync, 0);
        listener.Start();

        using var http = new HttpClient();
        var uri = $"http://127.0.0.1:{listener.BoundPort}{IppListenerService.PrinterEndpointPath}";

        // 1. Get-Printer-Attributes
        var getAttrs = await PostIppAsync(http, listener.BoundPort, BuildIppRequest(
            IppCodec.OpGetPrinterAttributes, 1,
            new[]
            {
                IppCodec.Charset("attributes-charset", "utf-8"),
                IppCodec.NaturalLanguage("attributes-natural-language", "zh-tw"),
                IppCodec.Uri("printer-uri", uri),
            }));
        Assert.Equal(IppCodec.StatusOk, getAttrs.OperationId);
        Assert.Equal("application/pdf", getAttrs.GetString("document-format-preferred"));

        // 2. Validate-Job
        var valResp = await PostIppAsync(http, listener.BoundPort, BuildIppRequest(
            IppCodec.OpValidateJob, 2,
            new[]
            {
                IppCodec.Charset("attributes-charset", "utf-8"),
                IppCodec.NaturalLanguage("attributes-natural-language", "zh-tw"),
                IppCodec.Uri("printer-uri", uri),
                IppCodec.Name("job-name", "Q4 Financial Report"),
                IppCodec.Name("requesting-user-name", "bob"),
                IppCodec.MimeMediaType("document-format", "application/pdf"),
            }));
        Assert.Equal(IppCodec.StatusOk, valResp.OperationId);

        // 3. Create-Job
        var createResp = await PostIppAsync(http, listener.BoundPort, BuildIppRequest(
            IppCodec.OpCreateJob, 3,
            new[]
            {
                IppCodec.Charset("attributes-charset", "utf-8"),
                IppCodec.NaturalLanguage("attributes-natural-language", "zh-tw"),
                IppCodec.Uri("printer-uri", uri),
                IppCodec.Name("job-name", "Q4 Financial Report"),
                IppCodec.Name("requesting-user-name", "bob"),
            }));
        Assert.Equal(IppCodec.StatusOk, createResp.OperationId);
        int ippJobId = createResp.GetInt("job-id")!.Value;

        // 4. Send-Document
        var pdfBytes = TestPdfFactory.CreateValidPdfBytes(3, "Report");
        var sendResp = await PostIppAsync(http, listener.BoundPort, BuildIppRequest(
            IppCodec.OpSendDocument, 4,
            new[]
            {
                IppCodec.Charset("attributes-charset", "utf-8"),
                IppCodec.NaturalLanguage("attributes-natural-language", "zh-tw"),
                IppCodec.Uri("printer-uri", uri),
                IppCodec.Int("job-id", ippJobId),
                IppCodec.MimeMediaType("document-format", "application/pdf"),
                IppCodec.Bool("last-document", true),
            },
            document: pdfBytes));
        Assert.Equal(IppCodec.StatusOk, sendResp.OperationId);

        // 5. Get-Job-Attributes
        var jobStatusResp = await PostIppAsync(http, listener.BoundPort, BuildIppRequest(
            IppCodec.OpGetJobAttributes, 5,
            new[]
            {
                IppCodec.Charset("attributes-charset", "utf-8"),
                IppCodec.NaturalLanguage("attributes-natural-language", "zh-tw"),
                IppCodec.Uri("printer-uri", uri),
                IppCodec.Int("job-id", ippJobId),
            }));
        Assert.Equal(9, jobStatusResp.GetInt("job-state"));

        var savedJob = await doneTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(JobStatus.Saved, savedJob.Status);
        Assert.Equal(3, savedJob.PageCount);
        Assert.NotNull(savedJob.OutputPath);
        Assert.True(File.Exists(savedJob.OutputPath));
        Assert.Contains("001_Q4 Financial Report.pdf", Path.GetFileName(savedJob.OutputPath));
        Assert.False(File.Exists(savedJob.TempPdfPath));

        using var opened = PdfDocument.Open(savedJob.OutputPath);
        Assert.Equal(3, opened.NumberOfPages);

        var history = scope.HistoryStore.QueryHistory();
        Assert.Single(history);
        Assert.Equal(JobStatus.Saved, history[0].Status);
        Assert.Equal("bob", history[0].RequestingUser);
    }

    [Fact]
    public async Task EndToEndCustomPaperAndOffsetTransformsPdfAndRecordsFinalSize()
    {
        using var scope = new TempTestScope();
        var active = scope.ProfileManager.GetActiveProfileSnapshot();
        active.IppDefaults.PaperPreset = PaperPresets.CustomName;
        active.IppDefaults.CustomWidthMm = 100.0;
        active.IppDefaults.CustomHeightMm = 150.0;
        active.Layout.ResizeMode = PageLayoutOptions.ResizeModeFit;
        active.Layout.OffsetXMm = 4.0;
        active.Layout.OffsetYMm = -3.0;
        scope.ProfileManager.UpsertProfile(active);

        var doneTcs = new TaskCompletionSource<JobRecord>(TaskCreationOptions.RunContinuationsAsynchronously);
        scope.Pipeline.JobProcessed += r => doneTcs.TrySetResult(r);
        scope.Pipeline.Start();

        await using var listener = new IppListenerService(
            scope.Paths, scope.ProfileManager, scope.HistoryStore, scope.Pipeline.EnqueueAsync, 0);
        listener.Start();

        using var http = new HttpClient();
        var uri = $"http://127.0.0.1:{listener.BoundPort}{IppListenerService.PrinterEndpointPath}";

        var getAttrs = await PostIppAsync(http, listener.BoundPort, BuildIppRequest(
            IppCodec.OpGetPrinterAttributes, 1,
            new[]
            {
                IppCodec.Charset("attributes-charset", "utf-8"),
                IppCodec.NaturalLanguage("attributes-natural-language", "zh-tw"),
                IppCodec.Uri("printer-uri", uri),
            }));
        Assert.Equal("custom_profile_100x150mm", getAttrs.GetString("media-default"));

        var resp = await PostIppAsync(http, listener.BoundPort, BuildIppRequest(
            IppCodec.OpPrintJob, 2,
            new[]
            {
                IppCodec.Charset("attributes-charset", "utf-8"),
                IppCodec.NaturalLanguage("attributes-natural-language", "zh-tw"),
                IppCodec.Uri("printer-uri", uri),
                IppCodec.Name("job-name", "TicketJob"),
                IppCodec.Name("requesting-user-name", "alice"),
                IppCodec.MimeMediaType("document-format", "application/pdf"),
            },
            document: TestPdfFactory.CreateValidPdfBytes(2, "Ticket")));
        Assert.Equal(IppCodec.StatusOk, resp.OperationId);

        var savedJob = await doneTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(JobStatus.Saved, savedJob.Status);
        Assert.True(File.Exists(savedJob.OutputPath));
        Assert.Equal(new FileInfo(savedJob.OutputPath!).Length, savedJob.FileSizeBytes);

        using var opened = PdfDocument.Open(savedJob.OutputPath!);
        Assert.Equal(2, opened.NumberOfPages);
        Assert.Equal(100.0 * 72.0 / 25.4, opened.GetPage(1).Width, precision: 2);
        Assert.Equal(150.0 * 72.0 / 25.4, opened.GetPage(1).Height, precision: 2);
    }

    [Fact]
    public async Task ChunkedAnd100ContinueThreeBurstAndRejectsAndRetriesWork()
    {
        using var scope = new TempTestScope();
        var processed = new List<JobRecord>();
        var signal = new SemaphoreSlim(0);
        scope.Pipeline.JobProcessed += r =>
        {
            lock (processed) processed.Add(r);
            signal.Release();
        };
        scope.Pipeline.Start();

        await using var listener = new IppListenerService(
            scope.Paths, scope.ProfileManager, scope.HistoryStore, scope.Pipeline.EnqueueAsync, 0);
        string? rejectedNotice = null;
        listener.NonPdfRejected += msg => rejectedNotice = msg;
        listener.Start();

        // A. Raw TCP chunked + Expect: 100-continue
        var pdfChunked = TestPdfFactory.CreateValidPdfBytes(2, "Chunked");
        var ippPrintJob = BuildIppRequest(
            IppCodec.OpPrintJob, 10,
            new[]
            {
                IppCodec.Charset("attributes-charset", "utf-8"),
                IppCodec.NaturalLanguage("attributes-natural-language", "en-us"),
                IppCodec.Uri("printer-uri", $"http://127.0.0.1:{listener.BoundPort}{IppListenerService.PrinterEndpointPath}"),
                IppCodec.Name("job-name", "ChunkedDoc"),
                IppCodec.MimeMediaType("document-format", "application/pdf"),
            },
            document: pdfChunked);

        using (var tcp = new TcpClient("127.0.0.1", listener.BoundPort))
        await using (var ns = tcp.GetStream())
        {
            var hdr = Encoding.ASCII.GetBytes(
                "POST /printers/PDFSaver HTTP/1.1\r\n" +
                $"Host: 127.0.0.1:{listener.BoundPort}\r\n" +
                "Content-Type: application/ipp\r\n" +
                "Transfer-Encoding: chunked\r\n" +
                "Expect: 100-continue\r\n" +
                "Connection: close\r\n\r\n");
            await ns.WriteAsync(hdr);
            await ns.FlushAsync();

            var contBuf = new byte[64];
            int cRead = await ns.ReadAsync(contBuf);
            var contText = Encoding.ASCII.GetString(contBuf, 0, cRead);
            Assert.Contains("100 Continue", contText);

            // Send in two chunks
            int split = ippPrintJob.Length / 2;
            await WriteChunkAsync(ns, ippPrintJob.AsMemory(0, split));
            await WriteChunkAsync(ns, ippPrintJob.AsMemory(split));
            await ns.WriteAsync("0\r\n\r\n"u8.ToArray());
            await ns.FlushAsync();

            using var respMs = new MemoryStream();
            await ns.CopyToAsync(respMs);
            var respStr = Encoding.ASCII.GetString(respMs.ToArray());
            Assert.Contains("200 OK", respStr);
        }

        Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(5)));

        // B. 3-burst sequential Print-Job
        using var http = new HttpClient();
        for (int i = 1; i <= 3; i++)
        {
            var resp = await PostIppAsync(http, listener.BoundPort, BuildIppRequest(
                IppCodec.OpPrintJob, 20 + i,
                new[]
                {
                    IppCodec.Charset("attributes-charset", "utf-8"),
                    IppCodec.NaturalLanguage("attributes-natural-language", "en-us"),
                    IppCodec.Uri("printer-uri", $"http://127.0.0.1:{listener.BoundPort}{IppListenerService.PrinterEndpointPath}"),
                    IppCodec.Name("job-name", $"Burst{i}"),
                },
                document: TestPdfFactory.CreateValidPdfBytes(1)));
            Assert.Equal(IppCodec.StatusOk, resp.OperationId);
        }

        for (int i = 0; i < 3; i++)
            Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal(4, Directory.GetFiles(scope.OutputDir, "*.pdf").Length);

        // C. Non-PDF rejection -> quarantined to rejected/, NOT in history
        var rejResp = await PostIppAsync(http, listener.BoundPort, BuildIppRequest(
            IppCodec.OpPrintJob, 30,
            new[]
            {
                IppCodec.Charset("attributes-charset", "utf-8"),
                IppCodec.NaturalLanguage("attributes-natural-language", "en-us"),
                IppCodec.Uri("printer-uri", $"http://127.0.0.1:{listener.BoundPort}{IppListenerService.PrinterEndpointPath}"),
                IppCodec.Name("job-name", "NotAPdf"),
            },
            document: "%!PS-Adobe-3.0\nshowpage\n"u8.ToArray()));
        Assert.Equal(IppCodec.StatusDocumentFormatNotSupported, rejResp.OperationId);
        Assert.NotNull(rejectedNotice);
        Assert.Single(Directory.GetFiles(scope.Paths.RejectedDir, "*.bin"));
        Assert.Equal(4, scope.HistoryStore.QueryHistory().Count);

        // D. Missing output folder -> Failed (preserved in failed/) -> Retry with override folder -> Saved
        var missingDir = Path.Combine(scope.RootDir, "missing_out");
        var active = scope.ProfileManager.GetActiveProfileSnapshot();
        active.Output.Folder = missingDir;
        scope.ProfileManager.UpsertProfile(active);

        var failResp = await PostIppAsync(http, listener.BoundPort, BuildIppRequest(
            IppCodec.OpPrintJob, 40,
            new[]
            {
                IppCodec.Charset("attributes-charset", "utf-8"),
                IppCodec.NaturalLanguage("attributes-natural-language", "en-us"),
                IppCodec.Uri("printer-uri", $"http://127.0.0.1:{listener.BoundPort}{IppListenerService.PrinterEndpointPath}"),
                IppCodec.Name("job-name", "RetryableDoc"),
            },
            document: TestPdfFactory.CreateValidPdfBytes(2)));
        Assert.Equal(IppCodec.StatusOk, failResp.OperationId);
        Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(5)));

        JobRecord failedJob;
        lock (processed) failedJob = processed.Last();
        Assert.Equal(JobStatus.Failed, failedJob.Status);
        Assert.True(File.Exists(Path.Combine(scope.Paths.FailedDir, $"{failedJob.Id}.pdf")));

        var retryDir = Path.Combine(scope.RootDir, "recovered_out");
        Directory.CreateDirectory(retryDir);
        var retried = await scope.Pipeline.RetryJobAsync(failedJob.Id, overrideOutputFolder: retryDir);
        Assert.NotNull(retried);
        Assert.Equal(JobStatus.Saved, retried.Status);
        Assert.StartsWith(retryDir, retried.OutputPath);
        Assert.True(File.Exists(retried.OutputPath!));
        Assert.False(File.Exists(Path.Combine(scope.Paths.FailedDir, $"{failedJob.Id}.pdf")));
    }

    [Fact]
    public async Task EnforcesMaxSizeLimitAndRecoversUnfinishedJobsOnStartup()
    {
        using var scope = new TempTestScope();
        scope.ProfileManager.UpdateSettings(s => s.MaxJobSizeMb = 1);
        scope.Pipeline.Start();

        await using var listener = new IppListenerService(
            scope.Paths, scope.ProfileManager, scope.HistoryStore, scope.Pipeline.EnqueueAsync, 0);
        listener.Start();

        // 1. Oversized (> 1 MB doc) rejected cleanly with HTTP 413 and recorded Failed
        var bigPayload = new byte[1024 * 1024 + 50_000];
        "%PDF-1.4\n"u8.CopyTo(bigPayload);
        var ippBig = BuildIppRequest(
            IppCodec.OpPrintJob, 50,
            new[]
            {
                IppCodec.Charset("attributes-charset", "utf-8"),
                IppCodec.NaturalLanguage("attributes-natural-language", "en-us"),
                IppCodec.Uri("printer-uri", $"http://127.0.0.1:{listener.BoundPort}{IppListenerService.PrinterEndpointPath}"),
                IppCodec.Name("job-name", "HugeDoc"),
            },
            document: bigPayload);

        using var http = new HttpClient();
        using var content = new ByteArrayContent(ippBig);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/ipp");
        using var resp = await http.PostAsync($"http://127.0.0.1:{listener.BoundPort}{IppListenerService.PrinterEndpointPath}", content);
        Assert.Equal(System.Net.HttpStatusCode.RequestEntityTooLarge, resp.StatusCode);

        var failed = scope.HistoryStore.QueryHistory(statusFilter: JobStatus.Failed);
        Assert.Single(failed);
        Assert.Contains("size-limit", failed[0].ErrorReason);

        // 2. Crash recovery: insert unfinished Received job + temp PDF, run StartupRecovery
        var doneTcs = new TaskCompletionSource<JobRecord>(TaskCreationOptions.RunContinuationsAsynchronously);
        scope.Pipeline.JobProcessed += r => { if (r.Id == "crashjob1") doneTcs.TrySetResult(r); };

        var tempPdf = Path.Combine(scope.Paths.JobsInDir, "crashjob1.pdf");
        File.WriteAllBytes(tempPdf, TestPdfFactory.CreateValidPdfBytes(4, "CrashRecovery"));
        var snapshot = scope.ProfileManager.GetActiveProfileSnapshot();
        scope.HistoryStore.InsertJob(new JobRecord
        {
            Id = "crashjob1",
            CreatedUtc = DateTimeOffset.UtcNow,
            Status = JobStatus.Received,
            TempPdfPath = tempPdf,
            ProfileSnapshotJson = ConfigStore.SerializeProfile(snapshot),
            ProfileId = snapshot.Id,
            ProfileNameDisplay = snapshot.Name,
            DocumentTitle = "RecoveredAfterCrash",
            RequestingUser = "tester",
        });

        var report = await scope.Recovery.RunAsync();
        Assert.Equal(1, report.RequeuedJobs);

        var recovered = await doneTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(JobStatus.Saved, recovered.Status);
        Assert.Equal(4, recovered.PageCount);
        Assert.True(File.Exists(recovered.OutputPath));
        Assert.False(File.Exists(tempPdf));
    }

    [Fact]
    public async Task MultiPrinterEndpointsRouteToBoundProfilesAndExpandPrinterToken()
    {
        using var scope = new TempTestScope();
        var invoiceDir = Path.Combine(scope.RootDir, "out_invoices");
        Directory.CreateDirectory(invoiceDir);

        var invoiceProfile = new PrintProfile
        {
            Id = Guid.NewGuid().ToString("D"),
            Name = "Invoice Letter",
            IppDefaults = new IppDefaults { PaperPreset = "Letter", ColorMode = "gray" },
            Output = new OutputOptions { Folder = invoiceDir },
            Naming = new NamingOptions { Template = "{printer}_{doc}" },
        };
        scope.ProfileManager.UpsertProfile(invoiceProfile);

        var primaryPrinter = scope.ProfileManager.GetPrinters().Single();
        var invoicePrinter = scope.ProfileManager.UpsertPrinter(new VirtualPrinterConfig
        {
            Name = "InvoicePrinter",
            ProfileId = invoiceProfile.Id,
        });

        var jobs = new List<JobRecord>();
        var signal = new SemaphoreSlim(0);
        scope.Pipeline.JobProcessed += r =>
        {
            lock (jobs) jobs.Add(r);
            signal.Release();
        };
        scope.Pipeline.Start();

        await using var listener = new IppListenerService(
            scope.Paths, scope.ProfileManager, scope.HistoryStore, scope.Pipeline.EnqueueAsync, 0);
        listener.Start();

        using var http = new HttpClient();
        var primaryUri = $"http://127.0.0.1:{listener.BoundPort}{primaryPrinter.EndpointPath}";
        var invoiceUri = $"http://127.0.0.1:{listener.BoundPort}{invoicePrinter.EndpointPath}";

        // Verify Get-Printer-Attributes advertises distinct names, UUIDs, and profile media defaults
        var primaryAttrs = await PostIppAsync(http, listener.BoundPort, BuildIppRequest(
            IppCodec.OpGetPrinterAttributes, 1,
            new[]
            {
                IppCodec.Charset("attributes-charset", "utf-8"),
                IppCodec.NaturalLanguage("attributes-natural-language", "en-us"),
                IppCodec.Uri("printer-uri", primaryUri),
            }), primaryPrinter.EndpointPath);
        Assert.Equal("PrintDrop", primaryAttrs.GetString("printer-name"));
        Assert.Equal($"urn:uuid:{primaryPrinter.Uuid}", primaryAttrs.GetString("printer-uuid"));
        Assert.Equal("iso_a4_210x297mm", primaryAttrs.GetString("media-default"));

        var invoiceAttrs = await PostIppAsync(http, listener.BoundPort, BuildIppRequest(
            IppCodec.OpGetPrinterAttributes, 2,
            new[]
            {
                IppCodec.Charset("attributes-charset", "utf-8"),
                IppCodec.NaturalLanguage("attributes-natural-language", "en-us"),
                IppCodec.Uri("printer-uri", invoiceUri),
            }), invoicePrinter.EndpointPath);
        Assert.Equal("InvoicePrinter", invoiceAttrs.GetString("printer-name"));
        Assert.Equal($"urn:uuid:{invoicePrinter.Uuid}", invoiceAttrs.GetString("printer-uuid"));
        Assert.Equal("na_letter_8.5x11in", invoiceAttrs.GetString("media-default"));

        // Print to InvoicePrinter -> must use bound Invoice Letter profile, folder, and {printer} token
        var invResp = await PostIppAsync(http, listener.BoundPort, BuildIppRequest(
            IppCodec.OpPrintJob, 3,
            new[]
            {
                IppCodec.Charset("attributes-charset", "utf-8"),
                IppCodec.NaturalLanguage("attributes-natural-language", "en-us"),
                IppCodec.Uri("printer-uri", invoiceUri),
                IppCodec.Name("job-name", "INV-2026-01"),
                IppCodec.MimeMediaType("document-format", "application/pdf"),
            },
            document: TestPdfFactory.CreateValidPdfBytes(1, "Invoice")), invoicePrinter.EndpointPath);
        Assert.Equal(IppCodec.StatusOk, invResp.OperationId);
        Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(5)));

        // Print to primary PrintDrop -> must follow active profile & primary folder
        var priResp = await PostIppAsync(http, listener.BoundPort, BuildIppRequest(
            IppCodec.OpPrintJob, 4,
            new[]
            {
                IppCodec.Charset("attributes-charset", "utf-8"),
                IppCodec.NaturalLanguage("attributes-natural-language", "en-us"),
                IppCodec.Uri("printer-uri", primaryUri),
                IppCodec.Name("job-name", "GeneralMemo"),
                IppCodec.MimeMediaType("document-format", "application/pdf"),
            },
            document: TestPdfFactory.CreateValidPdfBytes(1, "Memo")), primaryPrinter.EndpointPath);
        Assert.Equal(IppCodec.StatusOk, priResp.OperationId);
        Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(5)));

        var history = scope.HistoryStore.QueryHistory();
        Assert.Equal(2, history.Count);

        var invEntry = history.Single(h => h.DocumentTitle == "INV-2026-01");
        Assert.Equal("InvoicePrinter", invEntry.PrinterName);
        Assert.Equal("Invoice Letter", invEntry.ProfileNameDisplay);
        Assert.Equal("InvoicePrinter_INV-2026-01.pdf", invEntry.FileName);
        Assert.StartsWith(invoiceDir, invEntry.OutputPath);
        Assert.True(File.Exists(invEntry.OutputPath));

        var priEntry = history.Single(h => h.DocumentTitle == "GeneralMemo");
        Assert.Equal("PrintDrop", priEntry.PrinterName);
        Assert.StartsWith(scope.OutputDir, priEntry.OutputPath);
        Assert.True(File.Exists(priEntry.OutputPath));
    }

    private static async Task WriteChunkAsync(Stream s, ReadOnlyMemory<byte> chunk)
    {
        var sizeHdr = Encoding.ASCII.GetBytes($"{chunk.Length:x}\r\n");
        await s.WriteAsync(sizeHdr);
        await s.WriteAsync(chunk);
        await s.WriteAsync("\r\n"u8.ToArray());
    }
}
