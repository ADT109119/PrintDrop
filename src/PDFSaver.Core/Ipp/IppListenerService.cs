using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using PDFSaver.Core.Models;
using PDFSaver.Core.Processing;
using PDFSaver.Core.Storage;

namespace PDFSaver.Core.Ipp;

/// <summary>
/// Loopback HTTP/1.1 + IPP 2.0 server receiving native PDF print jobs without http.sys urlacl.
/// </summary>
public sealed class IppListenerService : IAsyncDisposable
{
    public const string PrinterEndpointPath = VirtualPrinterConfig.DefaultEndpointPath;

    private sealed class TrackedIppJob
    {
        public int IppJobId { get; init; }
        public string JobGuid { get; init; } = "";
        public string PrinterName { get; init; } = "PrintDrop";
        public string EndpointPath { get; init; } = PrinterEndpointPath;
        public PrintProfile ProfileSnapshot { get; init; } = new();
        public IppJobMetadata Metadata { get; init; } = new(0, "", "", "application/pdf", null, null, null);
        public int State; // 3=pending, 5=processing, 7=canceled, 8=aborted, 9=completed
    }

    private readonly AppPaths _paths;
    private readonly ProfileManager _profiles;
    private readonly HistoryStore _history;
    private readonly Func<string, Task> _enqueueJobAsync;
    private readonly int _requestedPort;

    private readonly TcpListener _listener;
    private readonly ConcurrentDictionary<int, TrackedIppJob> _trackedJobs = new();
    private readonly ConcurrentDictionary<Task, byte> _activeClients = new();
    private readonly long _startUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private int _nextIppJobId;
    private int _consecutiveRejects;

    public int BoundPort => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public event Action<string>? LogMessage;
    public event Action<string>? NonPdfRejected;

    public IppListenerService(
        AppPaths paths,
        ProfileManager profiles,
        HistoryStore history,
        Func<string, Task> enqueueJobAsync,
        int port)
    {
        _paths = paths;
        _profiles = profiles;
        _history = history;
        _enqueueJobAsync = enqueueJobAsync;
        _requestedPort = port;
        _listener = new TcpListener(IPAddress.Loopback, port);
    }

    public void Start()
    {
        _paths.EnsureDirectories();
        _listener.Start();
        _cts = new CancellationTokenSource();
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
        LogMessage?.Invoke($"IPP listener started on http://127.0.0.1:{BoundPort}{PrinterEndpointPath}");
    }

    public async Task StopAsync()
    {
        if (_cts == null) return;
        await _cts.CancelAsync();
        try { _listener.Stop(); } catch { }

        if (_acceptLoop != null)
        {
            try { await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
        }

        var pending = _activeClients.Keys.ToArray();
        if (pending.Length > 0)
        {
            try { await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
        }
        _cts.Dispose();
        _cts = null;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }

            var t = Task.Run(() => HandleClientAsync(client, ct), CancellationToken.None);
            _activeClients[t] = 0;
            _ = t.ContinueWith(done => _activeClients.TryRemove(done, out _), TaskScheduler.Default);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken serverCt)
    {
        using (client)
        {
            using var stream = client.GetStream();
            var reader = new Http11Framing.BufferedReader(stream);

            while (!serverCt.IsCancellationRequested)
            {
                var settings = _profiles.GetSettings();
                using var idleCts = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
                idleCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, settings.ReceiveIdleTimeoutSeconds)));

                HttpRequestHeader? header;
                try
                {
                    header = await Http11Framing.ReadHeaderAsync(reader, idleCts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    LogMessage?.Invoke($"HTTP header parse error: {ex.Message}");
                    break;
                }

                if (header == null)
                    break;

                if (!string.Equals(header.Method, "POST", StringComparison.OrdinalIgnoreCase))
                {
                    await Http11Framing.WriteResponseAsync(stream, 405, "Method Not Allowed", "text/plain",
                        "IPP requires POST"u8.ToArray(), true, serverCt);
                    break;
                }

                long maxBodyBytes = Math.Max(1L, settings.MaxJobSizeMb) * 1024L * 1024L + 1024L * 1024L;
                bool closeAfterResponse = header.CloseConnection;

                try
                {
                    if (header.ExpectContinue)
                        await Http11Framing.WriteContinueAsync(stream, serverCt);

                    using var totalCts = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
                    totalCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(30, settings.ReceiveTotalTimeoutSeconds)));

                    await using var bodyStream = Http11Framing.CreateBodyStream(reader, header, maxBodyBytes);
                    var ippReq = await IppCodec.ReadRequestHeaderAsync(bodyStream, totalCts.Token);

                    var (respBytes, forceClose) = await DispatchIppAsync(header.Path, ippReq, bodyStream, settings, totalCts.Token);
                    closeAfterResponse |= forceClose;

                    await Http11Framing.WriteResponseAsync(
                        stream, 200, "OK", "application/ipp", respBytes, closeAfterResponse, serverCt);

                    if (forceClose)
                    {
                        await ShutdownAndDrainAsync(client, stream, serverCt);
                        break;
                    }
                }
                catch (PayloadTooLargeException pex)
                {
                    LogMessage?.Invoke($"Payload too large: {pex.Message}");
                    await Http11Framing.WriteResponseAsync(
                        stream, 413, "Payload Too Large", "text/plain",
                        System.Text.Encoding.UTF8.GetBytes(pex.Message), true, serverCt);
                    await ShutdownAndDrainAsync(client, stream, serverCt);
                    break;
                }
                catch (Exception ex)
                {
                    LogMessage?.Invoke($"IPP request error: {ex.Message}");
                    try
                    {
                        await Http11Framing.WriteResponseAsync(
                            stream, 400, "Bad Request", "text/plain",
                            System.Text.Encoding.UTF8.GetBytes(ex.Message), true, serverCt);
                        await ShutdownAndDrainAsync(client, stream, serverCt);
                    }
                    catch { }
                    break;
                }

                if (closeAfterResponse)
                    break;
            }
        }
    }

    private async Task<(byte[] Response, bool ForceClose)> DispatchIppAsync(
        string requestPath,
        IppRequest req,
        Stream bodyStream,
        AppSettings settings,
        CancellationToken ct)
    {
        var printer = _profiles.ResolvePrinterByEndpoint(requestPath, req.GetString("printer-uri"));

        switch (req.OperationId)
        {
            case IppCodec.OpGetPrinterAttributes:
            {
                var snapshot = _profiles.ResolveProfileSnapshotForPrinter(printer);
                int uptime = Math.Max(1, (int)(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - _startUnix));
                int queued = _trackedJobs.Values.Count(j => Volatile.Read(ref j.State) is 3 or 5);
                var attrs = IppCodec.BuildPrinterAttributes(
                    BoundPort,
                    printer.EndpointPath,
                    printer.Name,
                    req.GetString("printer-uri"),
                    snapshot,
                    printer.Uuid,
                    queued,
                    uptime);

                return (IppCodec.BuildResponse(req.VersionMajor, req.VersionMinor, req.RequestId,
                    IppCodec.StatusOk, extraGroupTag: IppCodec.GroupPrinter, extraGroupAttrs: attrs), false);
            }

            case IppCodec.OpValidateJob:
            {
                var fmt = req.GetString("document-format");
                if (!string.IsNullOrWhiteSpace(fmt) &&
                    !fmt.Equals("application/pdf", StringComparison.OrdinalIgnoreCase) &&
                    !fmt.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase))
                {
                    return (IppCodec.BuildResponse(req.VersionMajor, req.VersionMinor, req.RequestId,
                        IppCodec.StatusDocumentFormatNotSupported), false);
                }

                return (IppCodec.BuildResponse(req.VersionMajor, req.VersionMinor, req.RequestId,
                    IppCodec.StatusOk), false);
            }

            case IppCodec.OpCreateJob:
            {
                var tracked = CreateTrackedJob(req, printer);
                var jobAttrs = IppCodec.BuildJobAttributes(
                    BoundPort, tracked.EndpointPath, tracked.IppJobId, 3, tracked.Metadata.DocumentName);
                return (IppCodec.BuildResponse(req.VersionMajor, req.VersionMinor, req.RequestId,
                    IppCodec.StatusOk, extraGroupTag: IppCodec.GroupJob, extraGroupAttrs: jobAttrs), false);
            }

            case IppCodec.OpSendDocument:
            case IppCodec.OpPrintJob:
            {
                TrackedIppJob tracked;
                if (req.OperationId == IppCodec.OpPrintJob)
                {
                    tracked = CreateTrackedJob(req, printer);
                }
                else
                {
                    int reqJobId = req.GetInt("job-id") ?? 0;
                    if (!_trackedJobs.TryGetValue(reqJobId, out var existing))
                        tracked = CreateTrackedJob(req, printer);
                    else
                        tracked = existing;
                }

                return await ReceiveDocumentStreamAsync(req, tracked, bodyStream, settings, ct);
            }

            case IppCodec.OpGetJobAttributes:
            {
                int id = req.GetInt("job-id") ?? 1;
                int state = _trackedJobs.TryGetValue(id, out var tracked)
                    ? Volatile.Read(ref tracked.State)
                    : 9;
                string name = tracked?.Metadata.DocumentName ?? $"job-{id}";
                string ep = tracked?.EndpointPath ?? printer.EndpointPath;
                var jobAttrs = IppCodec.BuildJobAttributes(BoundPort, ep, id, state, name);
                return (IppCodec.BuildResponse(req.VersionMajor, req.VersionMinor, req.RequestId,
                    IppCodec.StatusOk, extraGroupTag: IppCodec.GroupJob, extraGroupAttrs: jobAttrs), false);
            }

            case IppCodec.OpGetJobs:
                return (IppCodec.BuildResponse(req.VersionMajor, req.VersionMinor, req.RequestId, IppCodec.StatusOk), false);

            case IppCodec.OpCancelJob:
            {
                int id = req.GetInt("job-id") ?? 0;
                if (_trackedJobs.TryGetValue(id, out var tracked))
                    Volatile.Write(ref tracked.State, 7);
                return (IppCodec.BuildResponse(req.VersionMajor, req.VersionMinor, req.RequestId, IppCodec.StatusOk), false);
            }

            default:
                return (IppCodec.BuildResponse(req.VersionMajor, req.VersionMinor, req.RequestId,
                    IppCodec.StatusOperationNotSupported), false);
        }
    }

    private TrackedIppJob CreateTrackedJob(IppRequest req, VirtualPrinterConfig printer)
    {
        int ippJobId = Interlocked.Increment(ref _nextIppJobId);
        string jobGuid = Guid.NewGuid().ToString("N");
        var snapshot = _profiles.ResolveProfileSnapshotForPrinter(printer);
        var docName = req.GetString("job-name");
        if (string.IsNullOrWhiteSpace(docName))
            docName = $"Job-{jobGuid[..8]}";
        var user = req.GetString("requesting-user-name");
        if (string.IsNullOrWhiteSpace(user))
            user = Environment.UserName;

        var metadata = new IppJobMetadata(
            ippJobId,
            docName,
            user,
            req.GetString("document-format") ?? "application/pdf",
            req.GetString("media"),
            req.GetInt("orientation-requested"),
            req.GetString("print-color-mode"));

        var tracked = new TrackedIppJob
        {
            IppJobId = ippJobId,
            JobGuid = jobGuid,
            PrinterName = printer.Name,
            EndpointPath = printer.EndpointPath,
            ProfileSnapshot = snapshot,
            Metadata = metadata,
            State = 3,
        };
        _trackedJobs[ippJobId] = tracked;
        return tracked;
    }

    private async Task<(byte[] Response, bool ForceClose)> ReceiveDocumentStreamAsync(
        IppRequest req,
        TrackedIppJob tracked,
        Stream bodyStream,
        AppSettings settings,
        CancellationToken ct)
    {
        _paths.EnsureDirectories();
        long maxDocBytes = Math.Max(1L, settings.MaxJobSizeMb) * 1024L * 1024L;
        string tempPath = Path.Combine(_paths.JobsInDir, $"{tracked.JobGuid}.pdf.tmp");
        string finalInPath = Path.Combine(_paths.JobsInDir, $"{tracked.JobGuid}.pdf");
        string snapshotJson = ConfigStore.SerializeProfile(tracked.ProfileSnapshot);

        long totalBytes = 0;
        var head = new byte[5];
        int headFilled = 0;
        var buf = new byte[65536];

        try
        {
            await using (var fs = File.Create(tempPath))
            {
                while (true)
                {
                    int n = await bodyStream.ReadAsync(buf, ct);
                    if (n <= 0) break;

                    if (headFilled < head.Length)
                    {
                        int take = Math.Min(head.Length - headFilled, n);
                        Array.Copy(buf, 0, head, headFilled, take);
                        headFilled += take;

                        if (headFilled == head.Length && !PdfValidator.HasPdfMagic(head))
                        {
                            // Reject non-PDF input immediately before committing more disk space
                            await fs.DisposeAsync();
                            SaveRejectedSample(tracked.JobGuid, tempPath, buf, n);
                            Volatile.Write(ref tracked.State, 8);
                            int rejCount = Interlocked.Increment(ref _consecutiveRejects);
                            LogMessage?.Invoke($"Rejected non-PDF payload (magic mismatch, streak={rejCount}).");
                            NonPdfRejected?.Invoke($"Rejected non-PDF payload (streak={rejCount}).");

                            var errResp = IppCodec.BuildResponse(req.VersionMajor, req.VersionMinor, req.RequestId,
                                IppCodec.StatusDocumentFormatNotSupported);
                            return (errResp, true);
                        }
                    }

                    totalBytes += n;
                    if (totalBytes > maxDocBytes)
                        throw new PayloadTooLargeException($"PDF payload exceeded {settings.MaxJobSizeMb} MB limit.");

                    await fs.WriteAsync(buf.AsMemory(0, n), ct);
                }
            }

            if (totalBytes == 0)
            {
                DeleteIfExists(tempPath);
                Volatile.Write(ref tracked.State, 9);
                LogMessage?.Invoke($"Job {tracked.JobGuid} cancelled: 0-byte document stream.");
                var cancelAttrs = IppCodec.BuildJobAttributes(
                    BoundPort, tracked.EndpointPath, tracked.IppJobId, 9, tracked.Metadata.DocumentName);
                return (IppCodec.BuildResponse(req.VersionMajor, req.VersionMinor, req.RequestId,
                    IppCodec.StatusOk, extraGroupTag: IppCodec.GroupJob, extraGroupAttrs: cancelAttrs), false);
            }

            if (headFilled < 5 || !PdfValidator.HasPdfMagic(head))
            {
                SaveRejectedSample(tracked.JobGuid, tempPath, Array.Empty<byte>(), 0);
                Volatile.Write(ref tracked.State, 8);
                int rejCount = Interlocked.Increment(ref _consecutiveRejects);
                NonPdfRejected?.Invoke($"Rejected malformed short payload (streak={rejCount}).");
                return (IppCodec.BuildResponse(req.VersionMajor, req.VersionMinor, req.RequestId,
                    IppCodec.StatusDocumentFormatNotSupported), true);
            }

            Interlocked.Exchange(ref _consecutiveRejects, 0);
            File.Move(tempPath, finalInPath, overwrite: true);

            var job = new JobRecord
            {
                Id = tracked.JobGuid,
                CreatedUtc = DateTimeOffset.UtcNow,
                Status = JobStatus.Received,
                TempPdfPath = finalInPath,
                ProfileSnapshotJson = snapshotJson,
                ProfileId = tracked.ProfileSnapshot.Id,
                ProfileNameDisplay = tracked.ProfileSnapshot.Name,
                PrinterName = tracked.PrinterName,
                DocumentTitle = tracked.Metadata.DocumentName,
                RequestingUser = tracked.Metadata.RequestingUser,
                PageCount = 0,
                FileSizeBytes = totalBytes,
            };
            _history.InsertJob(job);

            Volatile.Write(ref tracked.State, 9);
            await _enqueueJobAsync(tracked.JobGuid);

            var okAttrs = IppCodec.BuildJobAttributes(
                BoundPort, tracked.EndpointPath, tracked.IppJobId, 9, tracked.Metadata.DocumentName);
            return (IppCodec.BuildResponse(req.VersionMajor, req.VersionMinor, req.RequestId,
                IppCodec.StatusOk, extraGroupTag: IppCodec.GroupJob, extraGroupAttrs: okAttrs), false);
        }
        catch (PayloadTooLargeException pex)
        {
            DeleteIfExists(tempPath);
            Volatile.Write(ref tracked.State, 8);
            RecordOversizedFailure(tracked, snapshotJson, totalBytes, pex.Message);
            throw;
        }
        catch
        {
            DeleteIfExists(tempPath);
            Volatile.Write(ref tracked.State, 8);
            throw;
        }
    }

    private void SaveRejectedSample(string jobGuid, string tempPath, byte[] extraBuf, int extraLen)
    {
        try
        {
            _paths.EnsureDirectories();
            var rejPath = Path.Combine(_paths.RejectedDir, $"{jobGuid}.bin");
            if (File.Exists(tempPath))
            {
                File.Move(tempPath, rejPath, overwrite: true);
            }
            if (extraLen > 0)
            {
                using var fs = new FileStream(rejPath, FileMode.Append, FileAccess.Write);
                fs.Write(extraBuf, 0, Math.Min(extraLen, 4096));
            }
        }
        catch
        {
            DeleteIfExists(tempPath);
        }
    }

    private void RecordOversizedFailure(TrackedIppJob tracked, string snapshotJson, long totalBytes, string reason)
    {
        var now = DateTimeOffset.UtcNow;
        var job = new JobRecord
        {
            Id = tracked.JobGuid,
            CreatedUtc = now,
            Status = JobStatus.Failed,
            TempPdfPath = "",
            ProfileSnapshotJson = snapshotJson,
            ProfileId = tracked.ProfileSnapshot.Id,
            ProfileNameDisplay = tracked.ProfileSnapshot.Name,
            PrinterName = tracked.PrinterName,
            DocumentTitle = tracked.Metadata.DocumentName,
            RequestingUser = tracked.Metadata.RequestingUser,
            PageCount = 0,
            FileSizeBytes = totalBytes,
            ErrorReason = $"size-limit: {reason}",
        };
        _history.InsertJob(job);
        _history.UpsertHistory(new HistoryEntry
        {
            Id = tracked.JobGuid,
            JobId = tracked.JobGuid,
            CreatedUtc = now,
            FileName = tracked.Metadata.DocumentName,
            OutputPath = "",
            FileSizeBytes = totalBytes,
            PageCount = 0,
            DocumentTitle = tracked.Metadata.DocumentName,
            RequestingUser = tracked.Metadata.RequestingUser,
            ProfileId = tracked.ProfileSnapshot.Id,
            ProfileNameDisplay = tracked.ProfileSnapshot.Name,
            PrinterName = tracked.PrinterName,
            Status = JobStatus.Failed,
            ErrorReason = job.ErrorReason,
        });
    }

    private static async Task ShutdownAndDrainAsync(TcpClient client, Stream stream, CancellationToken ct)
    {
        try { client.Client.Shutdown(SocketShutdown.Send); } catch { }
        using var drainCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        drainCts.CancelAfter(250);
        var scratch = new byte[16384];
        long drained = 0;
        const long maxDrain = 256 * 1024;
        try
        {
            while (drained < maxDrain)
            {
                int n = await stream.ReadAsync(scratch, drainCts.Token);
                if (n <= 0) break;
                drained += n;
            }
        }
        catch { }
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
        {
            try { File.Delete(path); } catch { }
        }
    }
}
