using PDFSaver.Core.Models;
using PDFSaver.Core.Processing;
using PDFSaver.Tests.Helpers;
using Xunit;

namespace PDFSaver.Tests;

public sealed class RetentionServiceTests
{
    private sealed class RecordingDeleter : IFileDeleter
    {
        public List<(string Path, bool Recycle)> Calls { get; } = new();

        public bool Delete(string path, bool recycle)
        {
            Calls.Add((path, recycle));
            if (File.Exists(path)) File.Delete(path);
            return true;
        }
    }

    [Fact]
    public void PrunesByMaxFilesAndMaxAgeWithoutTouchingUntrackedFiles()
    {
        var deleter = new RecordingDeleter();
        using var scope = new TempTestScope(deleter);

        var profile = scope.ProfileManager.GetActiveProfileSnapshot();
        profile.Retention = new RetentionOptions { Enabled = true, MaxFiles = 2, MaxAgeDays = 10, Mode = "recycle" };
        scope.ProfileManager.UpsertProfile(profile);

        // Untracked file inside the exact same output directory
        var untracked = Path.Combine(scope.OutputDir, "manual_external_file.pdf");
        File.WriteAllBytes(untracked, TestPdfFactory.CreateValidPdfBytes());

        var now = new DateTimeOffset(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);
        for (int i = 0; i < 4; i++)
        {
            var path = Path.Combine(scope.OutputDir, $"tracked_{i}.pdf");
            File.WriteAllBytes(path, TestPdfFactory.CreateValidPdfBytes());
            scope.HistoryStore.UpsertHistory(new HistoryEntry
            {
                Id = $"id_{i}",
                JobId = $"id_{i}",
                CreatedUtc = now.AddDays(-i * 4), // 0, -4, -8, -12 days
                FileName = Path.GetFileName(path),
                OutputPath = path,
                FileSizeBytes = 100,
                PageCount = 1,
                DocumentTitle = $"Doc{i}",
                RequestingUser = "u",
                ProfileId = profile.Id,
                ProfileNameDisplay = profile.Name,
                Status = JobStatus.Saved,
            });
        }

        int purged = scope.RetentionService.ApplyForProfile(profile, now);

        Assert.Equal(2, purged); // id_2 (over maxFiles) and id_3 (over maxFiles & maxAgeDays)
        Assert.True(File.Exists(Path.Combine(scope.OutputDir, "tracked_0.pdf")));
        Assert.True(File.Exists(Path.Combine(scope.OutputDir, "tracked_1.pdf")));
        Assert.False(File.Exists(Path.Combine(scope.OutputDir, "tracked_2.pdf")));
        Assert.False(File.Exists(Path.Combine(scope.OutputDir, "tracked_3.pdf")));
        Assert.True(File.Exists(untracked)); // External file NEVER touched
        Assert.All(deleter.Calls, c => Assert.True(c.Recycle));
        Assert.Equal(2, scope.HistoryStore.QueryHistory(statusFilter: JobStatus.Purged).Count);
    }

    [Fact]
    public void DeletedProfileHistoryUsesGlobalFallbackRetention()
    {
        var deleter = new RecordingDeleter();
        using var scope = new TempTestScope(deleter);

        var orphanFile = Path.Combine(scope.OutputDir, "orphan.pdf");
        File.WriteAllBytes(orphanFile, TestPdfFactory.CreateValidPdfBytes());
        scope.HistoryStore.UpsertHistory(new HistoryEntry
        {
            Id = "orphan_1",
            JobId = "orphan_1",
            CreatedUtc = DateTimeOffset.UtcNow.AddDays(-40),
            FileName = "orphan.pdf",
            OutputPath = orphanFile,
            FileSizeBytes = 100,
            PageCount = 1,
            DocumentTitle = "Orphan",
            RequestingUser = "u",
            ProfileId = "deleted-profile-guid",
            ProfileNameDisplay = "Old Profile",
            Status = JobStatus.Saved,
        });

        // Disabled fallback does nothing
        int none = scope.RetentionService.ApplyForAll(
            scope.ProfileManager.GetProfiles(),
            new RetentionOptions { Enabled = false, MaxFiles = 1, MaxAgeDays = 1 });
        Assert.Equal(0, none);
        Assert.True(File.Exists(orphanFile));

        // Enabled fallback with mode="delete" prunes permanently
        int pruned = scope.RetentionService.ApplyForAll(
            scope.ProfileManager.GetProfiles(),
            new RetentionOptions { Enabled = true, MaxFiles = 10, MaxAgeDays = 30, Mode = "delete" });
        Assert.Equal(1, pruned);
        Assert.False(File.Exists(orphanFile));
        Assert.Single(deleter.Calls);
        Assert.False(deleter.Calls[0].Recycle);
    }

    [Fact]
    public void FailedGovernanceRespectsMaxFilesAndAge()
    {
        using var scope = new TempTestScope();
        var now = DateTimeOffset.UtcNow;
        for (int i = 0; i < 4; i++)
        {
            var fp = Path.Combine(scope.Paths.FailedDir, $"f_{i}.pdf");
            File.WriteAllBytes(fp, TestPdfFactory.CreateValidPdfBytes());
            File.SetLastWriteTimeUtc(fp, now.UtcDateTime.AddDays(-i * 15)); // 0, 15, 30, 45 days
        }

        int deleted = scope.RetentionService.ApplyFailedGovernance(scope.Paths.FailedDir, retentionDays: 20, maxFiles: 2, nowOverride: now);
        Assert.Equal(2, deleted);
        Assert.Equal(2, Directory.GetFiles(scope.Paths.FailedDir, "*.pdf").Length);
    }

    [Fact]
    public void KeepPhysicalFilesUpdatesHistoryWithoutDeletingPhysicalFiles()
    {
        var deleter = new RecordingDeleter();
        using var scope = new TempTestScope(deleter);

        var profile = scope.ProfileManager.GetActiveProfileSnapshot();
        profile.Retention = new RetentionOptions
        {
            Enabled = true,
            MaxFiles = 1,
            MaxAgeDays = 10,
            Mode = "delete",
            KeepPhysicalFiles = true,
        };
        scope.ProfileManager.UpsertProfile(profile);

        var now = new DateTimeOffset(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);
        for (int i = 0; i < 3; i++)
        {
            var path = Path.Combine(scope.OutputDir, $"kept_{i}.pdf");
            File.WriteAllBytes(path, TestPdfFactory.CreateValidPdfBytes());
            scope.HistoryStore.UpsertHistory(new HistoryEntry
            {
                Id = $"kept_{i}",
                JobId = $"kept_{i}",
                CreatedUtc = now.AddDays(-i * 15), // 0, -15, -30 days
                FileName = Path.GetFileName(path),
                OutputPath = path,
                FileSizeBytes = 100,
                PageCount = 1,
                DocumentTitle = $"KeptDoc{i}",
                RequestingUser = "u",
                ProfileId = profile.Id,
                ProfileNameDisplay = profile.Name,
                Status = JobStatus.Saved,
            });
        }

        int purged = scope.RetentionService.ApplyForProfile(profile, now);

        Assert.Equal(2, purged);
        Assert.Empty(deleter.Calls);
        for (int i = 0; i < 3; i++)
            Assert.True(File.Exists(Path.Combine(scope.OutputDir, $"kept_{i}.pdf")));

        var purgedRows = scope.HistoryStore.QueryHistory(statusFilter: JobStatus.Purged);
        Assert.Equal(2, purgedRows.Count);
        Assert.All(purgedRows, r => Assert.Equal("Purged from history (file kept)", r.ErrorReason));
    }
}
