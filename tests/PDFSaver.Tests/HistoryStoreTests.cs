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

    [Fact]
    public void MigratesLegacySchemaWithoutPrinterNameAndSupportsSearchingByPrinterName()
    {
        using var scope = new TempTestScope();
        var legacyDbPath = Path.Combine(scope.RootDir, "legacy_history.db");

        // Build legacy schema without printer_name column
        using (var conn = new SqliteConnection($"Data Source={legacyDbPath};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE jobs (
                    id TEXT PRIMARY KEY, created_utc TEXT NOT NULL, status TEXT NOT NULL,
                    temp_pdf_path TEXT NOT NULL, profile_snapshot_json TEXT NOT NULL,
                    profile_id TEXT NOT NULL, profile_name_display TEXT NOT NULL,
                    document_title TEXT NOT NULL, requesting_user TEXT NOT NULL,
                    page_count INTEGER NOT NULL, file_size_bytes INTEGER NOT NULL,
                    output_path TEXT NULL, error_reason TEXT NULL
                );
                CREATE TABLE history (
                    id TEXT PRIMARY KEY, job_id TEXT NOT NULL, created_utc TEXT NOT NULL,
                    file_name TEXT NOT NULL, output_path TEXT NOT NULL,
                    file_size_bytes INTEGER NOT NULL, page_count INTEGER NOT NULL,
                    document_title TEXT NOT NULL, requesting_user TEXT NOT NULL,
                    profile_id TEXT NOT NULL, profile_name_display TEXT NOT NULL,
                    status TEXT NOT NULL, error_reason TEXT NULL
                );
                INSERT INTO history VALUES (
                    'legacy1', 'legacy1', '2026-10-01T00:00:00Z', 'old.pdf', 'D:\\old.pdf',
                    123, 1, 'OldDoc', 'u', 'p1', 'Default', 'Saved', NULL
                );
                """;
            cmd.ExecuteNonQuery();
        }

        // Opening HistoryStore should auto-add printer_name column without losing rows
        var migratedStore = new PDFSaver.Core.Storage.HistoryStore(legacyDbPath);
        var before = migratedStore.QueryHistory();
        Assert.Single(before);
        Assert.Equal("legacy1", before[0].Id);
        Assert.Equal("", before[0].PrinterName);

        migratedStore.UpsertHistory(new HistoryEntry
        {
            Id = "new1",
            JobId = "new1",
            CreatedUtc = DateTimeOffset.UtcNow,
            FileName = "new.pdf",
            OutputPath = Path.Combine(scope.OutputDir, "new.pdf"),
            FileSizeBytes = 500,
            PageCount = 2,
            DocumentTitle = "ShippingLabel",
            RequestingUser = "bob",
            ProfileId = "p1",
            ProfileNameDisplay = "Label",
            PrinterName = "EPSON LQ-310",
            Status = JobStatus.Saved,
        });

        var found = migratedStore.QueryHistory(search: "EPSON");
        Assert.Single(found);
        Assert.Equal("new1", found[0].Id);
        Assert.Equal("EPSON LQ-310", found[0].PrinterName);
    }
}
