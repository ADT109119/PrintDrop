using PDFSaver.Core.Models;
using PDFSaver.Core.Processing;
using PDFSaver.Core.Storage;

namespace PDFSaver.Core.Pipeline;

public sealed record StartupRecoveryReport(
    int RequeuedJobs,
    int MissingTempFailures,
    int ExternalDeletesReconciled,
    int RetentionPurged,
    int FailedFilesPurged);

/// <summary>
/// Reconciles unfinished jobs, missing external files, and retention policies on application startup.
/// </summary>
public sealed class StartupRecovery
{
    private readonly AppPaths _paths;
    private readonly ProfileManager _profiles;
    private readonly HistoryStore _history;
    private readonly RetentionService _retention;
    private readonly JobPipeline _pipeline;

    public StartupRecovery(
        AppPaths paths,
        ProfileManager profiles,
        HistoryStore history,
        RetentionService retention,
        JobPipeline pipeline)
    {
        _paths = paths;
        _profiles = profiles;
        _history = history;
        _retention = retention;
        _pipeline = pipeline;
    }

    public async Task<StartupRecoveryReport> RunAsync()
    {
        _paths.EnsureDirectories();

        int externalReconciled = _history.ReconcileExternalDeletes();

        int requeued = 0;
        int missing = 0;
        foreach (var job in _history.GetUnfinishedJobs())
        {
            if (File.Exists(job.TempPdfPath))
            {
                await _pipeline.EnqueueAsync(job.Id);
                requeued++;
            }
            else
            {
                const string reason = "Temporary PDF missing during startup recovery.";
                _history.UpdateJobState(job.Id, JobStatus.Failed, errorReason: reason);
                _history.UpsertHistory(new HistoryEntry
                {
                    Id = job.Id,
                    JobId = job.Id,
                    CreatedUtc = job.CreatedUtc,
                    FileName = job.DocumentTitle,
                    OutputPath = "",
                    FileSizeBytes = job.FileSizeBytes,
                    PageCount = job.PageCount,
                    DocumentTitle = job.DocumentTitle,
                    RequestingUser = job.RequestingUser,
                    ProfileId = job.ProfileId,
                    ProfileNameDisplay = job.ProfileNameDisplay,
                    Status = JobStatus.Failed,
                    ErrorReason = reason,
                });
                missing++;
            }
        }

        var settings = _profiles.GetSettings();
        int retentionPurged = _retention.ApplyForAll(_profiles.GetProfiles(), settings.FallbackRetention);
        int failedPurged = _retention.ApplyFailedGovernance(_paths.FailedDir, settings.FailedRetentionDays, settings.FailedMaxFiles);

        return new StartupRecoveryReport(requeued, missing, externalReconciled, retentionPurged, failedPurged);
    }
}
