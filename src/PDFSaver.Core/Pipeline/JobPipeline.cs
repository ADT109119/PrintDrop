using System.Globalization;
using System.Threading.Channels;
using PDFSaver.Core.Models;
using PDFSaver.Core.Processing;
using PDFSaver.Core.Storage;

namespace PDFSaver.Core.Pipeline;

/// <summary>
/// Serial single-consumer background pipeline validating received PDFs, saving atomically, and pruning history.
/// </summary>
public sealed class JobPipeline : IAsyncDisposable
{
    private sealed record WorkItem(string JobId, string? OverrideOutputFolder, TaskCompletionSource<JobRecord?>? Completion);

    private readonly AppPaths _paths;
    private readonly HistoryStore _history;
    private readonly PdfValidator _validator;
    private readonly OutputService _output;
    private readonly RetentionService _retention;

    private readonly Channel<WorkItem> _channel = Channel.CreateUnbounded<WorkItem>(
        new UnboundedChannelOptions { SingleReader = true });
    private CancellationTokenSource? _cts;
    private Task? _worker;

    public event Action<JobRecord>? JobProcessed;

    public JobPipeline(
        AppPaths paths,
        HistoryStore history,
        PdfValidator validator,
        OutputService output,
        RetentionService retention)
    {
        _paths = paths;
        _history = history;
        _validator = validator;
        _output = output;
        _retention = retention;
    }

    public void Start()
    {
        if (_worker != null) return;
        _cts = new CancellationTokenSource();
        _worker = Task.Run(() => WorkerLoopAsync(_cts.Token));
    }

    public async Task StopAsync()
    {
        if (_worker == null || _cts == null) return;
        _channel.Writer.TryComplete();
        await _cts.CancelAsync();
        try { await _worker.WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
        _cts.Dispose();
        _cts = null;
        _worker = null;
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    public Task EnqueueAsync(string jobId)
        => _channel.Writer.WriteAsync(new WorkItem(jobId, null, null)).AsTask();

    public async Task<JobRecord?> RetryJobAsync(string jobId, string? overrideOutputFolder = null)
    {
        var job = _history.GetJobById(jobId);
        if (job == null)
            return null;

        string failedCandidate = Path.Combine(_paths.FailedDir, $"{jobId}.pdf");
        string sourcePath = File.Exists(job.TempPdfPath)
            ? job.TempPdfPath
            : failedCandidate;

        if (!File.Exists(sourcePath))
            throw new FileNotFoundException($"Retained PDF for job '{jobId}' no longer exists.", sourcePath);

        string? nextSnapshotJson = null;
        if (!string.IsNullOrWhiteSpace(overrideOutputFolder))
        {
            var profile = ConfigStore.DeserializeProfile(job.ProfileSnapshotJson);
            profile.Output.Folder = overrideOutputFolder;
            nextSnapshotJson = ConfigStore.SerializeProfile(profile);
        }

        _history.UpdateJobState(
            jobId,
            JobStatus.Received,
            errorReason: null,
            tempPdfPath: sourcePath,
            profileSnapshotJson: nextSnapshotJson);

        var tcs = new TaskCompletionSource<JobRecord?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await _channel.Writer.WriteAsync(new WorkItem(jobId, overrideOutputFolder, tcs));
        return await tcs.Task;
    }

    private async Task WorkerLoopAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var item in _channel.Reader.ReadAllAsync(ct))
            {
                JobRecord? result = null;
                try
                {
                    result = ProcessJob(item.JobId, item.OverrideOutputFolder);
                }
                catch (Exception ex)
                {
                    var failed = _history.GetJobById(item.JobId);
                    if (failed != null)
                        result = MarkJobFailed(failed, ConfigStore.DeserializeProfile(failed.ProfileSnapshotJson), $"Unexpected pipeline error: {ex.Message}");
                }
                finally
                {
                    item.Completion?.TrySetResult(result);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Graceful shutdown
        }
    }

    private JobRecord? ProcessJob(string jobId, string? overrideOutputFolder)
    {
        var job = _history.GetJobById(jobId);
        if (job == null) return null;

        var profile = ConfigStore.DeserializeProfile(job.ProfileSnapshotJson);
        if (!string.IsNullOrWhiteSpace(overrideOutputFolder))
            profile.Output.Folder = overrideOutputFolder;

        string sourcePath = job.TempPdfPath;
        int pageCount = job.PageCount;
        long fileSize = job.FileSizeBytes;

        if (job.Status == JobStatus.Received || pageCount <= 0)
        {
            var validation = _validator.Validate(sourcePath);
            if (!validation.IsValid)
                return MarkJobFailed(job, profile, validation.ErrorReason ?? "PDF validation failed.");

            pageCount = validation.PageCount;
            fileSize = validation.FileSizeBytes;
            _history.UpdateJobState(jobId, JobStatus.Validated, pageCount: pageCount, fileSizeBytes: fileSize);
        }

        var localNow = DateTimeOffset.Now;
        int seq = _history.NextSequence(localNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var namingCtx = new NamingContext(
            localNow,
            seq,
            job.DocumentTitle,
            job.RequestingUser,
            profile.Name,
            pageCount,
            job.PrinterName);

        var saveResult = _output.SavePdf(sourcePath, profile, namingCtx);
        if (!saveResult.Success || string.IsNullOrWhiteSpace(saveResult.FinalPath))
            return MarkJobFailed(job, profile, saveResult.ErrorReason ?? "Output save failed.");

        long finalSize = saveResult.FinalSizeBytes ?? fileSize;
        DeleteTempIfExists(sourcePath);

        _history.UpdateJobState(
            jobId,
            JobStatus.Saved,
            pageCount: pageCount,
            fileSizeBytes: finalSize,
            outputPath: saveResult.FinalPath,
            errorReason: null);

        _history.UpsertHistory(new HistoryEntry
        {
            Id = jobId,
            JobId = jobId,
            CreatedUtc = job.CreatedUtc,
            FileName = Path.GetFileName(saveResult.FinalPath),
            OutputPath = saveResult.FinalPath,
            FileSizeBytes = finalSize,
            PageCount = pageCount,
            DocumentTitle = job.DocumentTitle,
            RequestingUser = job.RequestingUser,
            ProfileId = profile.Id,
            ProfileNameDisplay = profile.Name,
            PrinterName = job.PrinterName,
            Status = JobStatus.Saved,
            ErrorReason = null,
        });

        _retention.ApplyForProfile(profile);

        var updated = _history.GetJobById(jobId);
        if (updated != null)
            JobProcessed?.Invoke(updated);
        return updated;
    }

    private JobRecord? MarkJobFailed(JobRecord job, PrintProfile profile, string reason)
    {
        _paths.EnsureDirectories();
        string failedPath = Path.Combine(_paths.FailedDir, $"{job.Id}.pdf");
        string currentTemp = job.TempPdfPath;

        if (!string.Equals(currentTemp, failedPath, StringComparison.OrdinalIgnoreCase) && File.Exists(currentTemp))
        {
            try
            {
                File.Move(currentTemp, failedPath, overwrite: true);
                currentTemp = failedPath;
            }
            catch
            {
                // Keep original path if move fails
            }
        }

        _history.UpdateJobState(
            job.Id,
            JobStatus.Failed,
            pageCount: job.PageCount,
            fileSizeBytes: job.FileSizeBytes,
            errorReason: reason,
            tempPdfPath: currentTemp);

        _history.UpsertHistory(new HistoryEntry
        {
            Id = job.Id,
            JobId = job.Id,
            CreatedUtc = job.CreatedUtc,
            FileName = job.DocumentTitle,
            OutputPath = File.Exists(currentTemp) ? currentTemp : "",
            FileSizeBytes = job.FileSizeBytes,
            PageCount = job.PageCount,
            DocumentTitle = job.DocumentTitle,
            RequestingUser = job.RequestingUser,
            ProfileId = profile.Id,
            ProfileNameDisplay = profile.Name,
            PrinterName = job.PrinterName,
            Status = JobStatus.Failed,
            ErrorReason = reason,
        });

        var updated = _history.GetJobById(job.Id);
        if (updated != null)
            JobProcessed?.Invoke(updated);
        return updated;
    }

    private static void DeleteTempIfExists(string path)
    {
        if (File.Exists(path))
        {
            try { File.Delete(path); } catch { }
        }
    }
}
