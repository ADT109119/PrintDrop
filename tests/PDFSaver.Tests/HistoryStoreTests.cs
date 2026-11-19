using Microsoft.Data.Sqlite;
using PDFSaver.Core.Models;
using PDFSaver.Tests.Helpers;
using Xunit;

namespace PDFSaver.Tests;

public sealed class HistoryStoreTests
{
    [Fact]
    public void SqliteUsesWalMode()
    {
        using var scope = new TempTestScope();
        using var conn = new SqliteConnection($"Data Source={scope.Paths.HistoryDbPath};Pooling=False");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode;";
        var mode = cmd.ExecuteScalar()?.ToString();

        Assert.Equal("wal", mode, ignoreCase: true);
    }

    [Fact]
    public async Task ConcurrentNextSequenceProducesContiguousUniqueNumbersPerDay()
    {
        using var scope = new TempTestScope();

        var tasks = Enumerable.Range(0, 20)
            .Select(_ => Task.Run(() => scope.HistoryStore.NextSequence("2026-11-19")))
            .ToArray();
        var seqs = await Task.WhenAll(tasks);

        Assert.Equal(Enumerable.Range(1, 20), seqs.OrderBy(x => x));
        Assert.Equal(1, scope.HistoryStore.NextSequence("2026-11-20"));
    }

    [Fact]
    public void QueryFiltersAndExternalDeleteReconciliationWorkCorrectly()
    {
        using var scope = new TempTestScope();
        var existingFile = Path.Combine(scope.OutputDir, "exists.pdf");
        File.WriteAllBytes(existingFile, TestPdfFactory.CreateValidPdfBytes());
        var missingFile = Path.Combine(scope.OutputDir, "deleted_externally.pdf");

        scope.HistoryStore.UpsertHistory(new HistoryEntry
        {
            Id = "h1",
            JobId = "j1",
            CreatedUtc = DateTimeOffset.UtcNow,
            FileName = "exists.pdf",
            OutputPath = existingFile,
            FileSizeBytes = 100,
            PageCount = 1,
            DocumentTitle = "Invoice Alpha",
            RequestingUser = "alice",
            ProfileId = "p1",
            ProfileNameDisplay = "Default",
            Status = JobStatus.Saved,
        });
        scope.HistoryStore.UpsertHistory(new HistoryEntry
        {
            Id = "h2",
            JobId = "j2",
            CreatedUtc = DateTimeOffset.UtcNow.AddMinutes(-1),
            FileName = "deleted_externally.pdf",
            OutputPath = missingFile,
            FileSizeBytes = 200,
            PageCount = 2,
            DocumentTitle = "Receipt Beta",
            RequestingUser = "alice",
            ProfileId = "p1",
            ProfileNameDisplay = "Default",
            Status = JobStatus.Saved,
        });

        int reconciled = scope.HistoryStore.ReconcileExternalDeletes();
        Assert.Equal(1, reconciled);

        var saved = scope.HistoryStore.QueryHistory(statusFilter: JobStatus.Saved);
        Assert.Single(saved);
        Assert.Equal("h1", saved[0].Id);

        var purgedExt = scope.HistoryStore.QueryHistory(statusFilter: JobStatus.PurgedExternal);
        Assert.Single(purgedExt);
        Assert.Equal("h2", purgedExt[0].Id);

        var search = scope.HistoryStore.QueryHistory(search: "Invoice");
        Assert.Single(search);
        Assert.Equal("h1", search[0].Id);
    }
}
