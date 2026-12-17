using System.Globalization;
using Microsoft.Data.Sqlite;
using PDFSaver.Core.Models;

namespace PDFSaver.Core.Storage;

/// <summary>
/// SQLite WAL persistence for job state machine, history entries, and crash-safe daily sequence counters.
/// </summary>
public sealed class HistoryStore
{
    private readonly string _connectionString;
    private readonly object _seqLock = new();

    public HistoryStore(string dbPath)
    {
        var dir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        EnsureSchema();
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000; PRAGMA synchronous=NORMAL;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    private void EnsureSchema()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS jobs (
                id TEXT PRIMARY KEY,
                created_utc TEXT NOT NULL,
                status TEXT NOT NULL,
                temp_pdf_path TEXT NOT NULL,
                profile_snapshot_json TEXT NOT NULL,
                profile_id TEXT NOT NULL,
                profile_name_display TEXT NOT NULL,
                printer_name TEXT NOT NULL DEFAULT '',
                document_title TEXT NOT NULL,
                requesting_user TEXT NOT NULL,
                page_count INTEGER NOT NULL,
                file_size_bytes INTEGER NOT NULL,
                output_path TEXT NULL,
                error_reason TEXT NULL
            );

            CREATE TABLE IF NOT EXISTS history (
                id TEXT PRIMARY KEY,
                job_id TEXT NOT NULL,
                created_utc TEXT NOT NULL,
                file_name TEXT NOT NULL,
                output_path TEXT NOT NULL,
                file_size_bytes INTEGER NOT NULL,
                page_count INTEGER NOT NULL,
                document_title TEXT NOT NULL,
                requesting_user TEXT NOT NULL,
                profile_id TEXT NOT NULL,
                profile_name_display TEXT NOT NULL,
                printer_name TEXT NOT NULL DEFAULT '',
                status TEXT NOT NULL,
                error_reason TEXT NULL
            );

            CREATE TABLE IF NOT EXISTS seq_counters (
                day TEXT PRIMARY KEY,
                value INTEGER NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_history_created ON history(created_utc DESC);
            CREATE INDEX IF NOT EXISTS idx_history_profile_status ON history(profile_id, status);
            CREATE INDEX IF NOT EXISTS idx_jobs_status ON jobs(status);
            """;
        cmd.ExecuteNonQuery();

        EnsureColumnExists(conn, "jobs", "printer_name", "TEXT NOT NULL DEFAULT ''");
        EnsureColumnExists(conn, "history", "printer_name", "TEXT NOT NULL DEFAULT ''");
    }

    private static void EnsureColumnExists(SqliteConnection conn, string tableName, string columnName, string columnDef)
    {
        using var check = conn.CreateCommand();
        check.CommandText = $"PRAGMA table_info({tableName});";
        using var reader = check.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
                return;
        }

        using var alter = conn.CreateCommand();
        alter.CommandText = $"ALTER TABLE {tableName} ADD COLUMN {columnName} {columnDef};";
        alter.ExecuteNonQuery();
    }

    /// <summary>
    /// Atomically increments and returns the daily sequence counter inside a BEGIN IMMEDIATE transaction.
    /// </summary>
    public int NextSequence(string dayKey)
    {
        lock (_seqLock)
        {
            using var conn = OpenConnection();
            using var begin = conn.CreateCommand();
            begin.CommandText = "BEGIN IMMEDIATE;";
            begin.ExecuteNonQuery();

            try
            {
                using var upsert = conn.CreateCommand();
                upsert.CommandText = """
                    INSERT INTO seq_counters(day, value) VALUES(@day, 1)
                    ON CONFLICT(day) DO UPDATE SET value = value + 1
                    RETURNING value;
                    """;
                upsert.Parameters.AddWithValue("@day", dayKey);
                var result = Convert.ToInt32(upsert.ExecuteScalar(), CultureInfo.InvariantCulture);

                using var commit = conn.CreateCommand();
                commit.CommandText = "COMMIT;";
                commit.ExecuteNonQuery();
                return result;
            }
            catch
            {
                using var rollback = conn.CreateCommand();
                rollback.CommandText = "ROLLBACK;";
                rollback.ExecuteNonQuery();
                throw;
            }
        }
    }

    public void InsertJob(JobRecord job)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO jobs (
                id, created_utc, status, temp_pdf_path, profile_snapshot_json,
                profile_id, profile_name_display, printer_name, document_title, requesting_user,
                page_count, file_size_bytes, output_path, error_reason
            ) VALUES (
                @id, @created, @status, @temp, @snap,
                @pid, @pname, @prname, @doc, @user,
                @pages, @bytes, @out, @err
            );
            """;
        BindJobParams(cmd, job);
        cmd.ExecuteNonQuery();
    }

    public void UpdateJobState(
        string jobId,
        JobStatus status,
        int? pageCount = null,
        long? fileSizeBytes = null,
        string? outputPath = null,
        string? errorReason = null,
        string? tempPdfPath = null,
        string? profileSnapshotJson = null)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE jobs SET
                status = @status,
                page_count = COALESCE(@pages, page_count),
                file_size_bytes = COALESCE(@bytes, file_size_bytes),
                output_path = COALESCE(@out, output_path),
                error_reason = @err,
                temp_pdf_path = COALESCE(@temp, temp_pdf_path),
                profile_snapshot_json = COALESCE(@snap, profile_snapshot_json)
            WHERE id = @id;
            """;
        cmd.Parameters.AddWithValue("@id", jobId);
        cmd.Parameters.AddWithValue("@status", status.ToString());
        cmd.Parameters.AddWithValue("@pages", (object?)pageCount ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@bytes", (object?)fileSizeBytes ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@out", (object?)outputPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@err", (object?)errorReason ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@temp", (object?)tempPdfPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@snap", (object?)profileSnapshotJson ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public JobRecord? GetJobById(string jobId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM jobs WHERE id = @id LIMIT 1;";
        cmd.Parameters.AddWithValue("@id", jobId);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadJob(reader) : null;
    }

    public List<JobRecord> GetUnfinishedJobs()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT * FROM jobs
            WHERE status IN ('Received', 'Validated')
            ORDER BY created_utc ASC;
            """;
        using var reader = cmd.ExecuteReader();
        var list = new List<JobRecord>();
        while (reader.Read())
            list.Add(ReadJob(reader));
        return list;
    }

    public void UpsertHistory(HistoryEntry entry)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO history (
                id, job_id, created_utc, file_name, output_path,
                file_size_bytes, page_count, document_title, requesting_user,
                profile_id, profile_name_display, printer_name, status, error_reason
            ) VALUES (
                @id, @jid, @created, @fname, @out,
                @bytes, @pages, @doc, @user,
                @pid, @pname, @prname, @status, @err
            )
            ON CONFLICT(id) DO UPDATE SET
                file_name = excluded.file_name,
                output_path = excluded.output_path,
                file_size_bytes = excluded.file_size_bytes,
                page_count = excluded.page_count,
                printer_name = excluded.printer_name,
                status = excluded.status,
                error_reason = excluded.error_reason;
            """;
        cmd.Parameters.AddWithValue("@id", entry.Id);
        cmd.Parameters.AddWithValue("@jid", entry.JobId);
        cmd.Parameters.AddWithValue("@created", entry.CreatedUtc.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@fname", entry.FileName);
        cmd.Parameters.AddWithValue("@out", entry.OutputPath);
        cmd.Parameters.AddWithValue("@bytes", entry.FileSizeBytes);
        cmd.Parameters.AddWithValue("@pages", entry.PageCount);
        cmd.Parameters.AddWithValue("@doc", entry.DocumentTitle);
        cmd.Parameters.AddWithValue("@user", entry.RequestingUser);
        cmd.Parameters.AddWithValue("@pid", entry.ProfileId);
        cmd.Parameters.AddWithValue("@pname", entry.ProfileNameDisplay);
        cmd.Parameters.AddWithValue("@prname", entry.PrinterName ?? "");
        cmd.Parameters.AddWithValue("@status", entry.Status.ToString());
        cmd.Parameters.AddWithValue("@err", (object?)entry.ErrorReason ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public List<HistoryEntry> QueryHistory(string? search = null, JobStatus? statusFilter = null)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        var clauses = new List<string>();
        if (statusFilter.HasValue)
        {
            clauses.Add("status = @status");
            cmd.Parameters.AddWithValue("@status", statusFilter.Value.ToString());
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            clauses.Add("(file_name LIKE @q OR document_title LIKE @q OR profile_name_display LIKE @q OR printer_name LIKE @q OR output_path LIKE @q)");
            cmd.Parameters.AddWithValue("@q", $"%{search.Trim()}%");
        }

        var where = clauses.Count > 0 ? "WHERE " + string.Join(" AND ", clauses) : "";
        cmd.CommandText = $"SELECT * FROM history {where} ORDER BY created_utc DESC;";

        using var reader = cmd.ExecuteReader();
        var list = new List<HistoryEntry>();
        while (reader.Read())
            list.Add(ReadHistory(reader));
        return list;
    }

    public List<HistoryEntry> GetSavedEntriesByProfile(string profileId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT * FROM history
            WHERE profile_id = @pid AND status = 'Saved'
            ORDER BY created_utc DESC;
            """;
        cmd.Parameters.AddWithValue("@pid", profileId);

        using var reader = cmd.ExecuteReader();
        var list = new List<HistoryEntry>();
        while (reader.Read())
            list.Add(ReadHistory(reader));
        return list;
    }

    public List<HistoryEntry> GetSavedEntriesForDeletedProfiles(IReadOnlySet<string> existingProfileIds)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM history WHERE status = 'Saved' ORDER BY created_utc DESC;";
        using var reader = cmd.ExecuteReader();
        var list = new List<HistoryEntry>();
        while (reader.Read())
        {
            var entry = ReadHistory(reader);
            if (!existingProfileIds.Contains(entry.ProfileId))
                list.Add(entry);
        }
        return list;
    }

    public void UpdateHistoryStatus(string historyId, JobStatus status, string? errorReason = null)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE history SET status = @status, error_reason = @err WHERE id = @id;";
        cmd.Parameters.AddWithValue("@id", historyId);
        cmd.Parameters.AddWithValue("@status", status.ToString());
        cmd.Parameters.AddWithValue("@err", (object?)errorReason ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public void DeleteHistoryRow(string historyId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM history WHERE id = @id;";
        cmd.Parameters.AddWithValue("@id", historyId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Marks Saved history entries whose physical file no longer exists on disk as PurgedExternal.
    /// </summary>
    public int ReconcileExternalDeletes()
    {
        var saved = QueryHistory(statusFilter: JobStatus.Saved);
        int updated = 0;
        foreach (var row in saved)
        {
            if (string.IsNullOrWhiteSpace(row.OutputPath) || !File.Exists(row.OutputPath))
            {
                UpdateHistoryStatus(row.Id, JobStatus.PurgedExternal, "File removed externally");
                updated++;
            }
        }
        return updated;
    }

    private static void BindJobParams(SqliteCommand cmd, JobRecord job)
    {
        cmd.Parameters.AddWithValue("@id", job.Id);
        cmd.Parameters.AddWithValue("@created", job.CreatedUtc.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@status", job.Status.ToString());
        cmd.Parameters.AddWithValue("@temp", job.TempPdfPath);
        cmd.Parameters.AddWithValue("@snap", job.ProfileSnapshotJson);
        cmd.Parameters.AddWithValue("@pid", job.ProfileId);
        cmd.Parameters.AddWithValue("@pname", job.ProfileNameDisplay);
        cmd.Parameters.AddWithValue("@prname", job.PrinterName ?? "");
        cmd.Parameters.AddWithValue("@doc", job.DocumentTitle);
        cmd.Parameters.AddWithValue("@user", job.RequestingUser);
        cmd.Parameters.AddWithValue("@pages", job.PageCount);
        cmd.Parameters.AddWithValue("@bytes", job.FileSizeBytes);
        cmd.Parameters.AddWithValue("@out", (object?)job.OutputPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@err", (object?)job.ErrorReason ?? DBNull.Value);
    }

    private static JobRecord ReadJob(SqliteDataReader r) => new()
    {
        Id = r.GetString(r.GetOrdinal("id")),
        CreatedUtc = DateTimeOffset.Parse(r.GetString(r.GetOrdinal("created_utc")), CultureInfo.InvariantCulture),
        Status = Enum.Parse<JobStatus>(r.GetString(r.GetOrdinal("status"))),
        TempPdfPath = r.GetString(r.GetOrdinal("temp_pdf_path")),
        ProfileSnapshotJson = r.GetString(r.GetOrdinal("profile_snapshot_json")),
        ProfileId = r.GetString(r.GetOrdinal("profile_id")),
        ProfileNameDisplay = r.GetString(r.GetOrdinal("profile_name_display")),
        PrinterName = r.IsDBNull(r.GetOrdinal("printer_name")) ? "" : r.GetString(r.GetOrdinal("printer_name")),
        DocumentTitle = r.GetString(r.GetOrdinal("document_title")),
        RequestingUser = r.GetString(r.GetOrdinal("requesting_user")),
        PageCount = r.GetInt32(r.GetOrdinal("page_count")),
        FileSizeBytes = r.GetInt64(r.GetOrdinal("file_size_bytes")),
        OutputPath = r.IsDBNull(r.GetOrdinal("output_path")) ? null : r.GetString(r.GetOrdinal("output_path")),
        ErrorReason = r.IsDBNull(r.GetOrdinal("error_reason")) ? null : r.GetString(r.GetOrdinal("error_reason")),
    };

    private static HistoryEntry ReadHistory(SqliteDataReader r) => new()
    {
        Id = r.GetString(r.GetOrdinal("id")),
        JobId = r.GetString(r.GetOrdinal("job_id")),
        CreatedUtc = DateTimeOffset.Parse(r.GetString(r.GetOrdinal("created_utc")), CultureInfo.InvariantCulture),
        FileName = r.GetString(r.GetOrdinal("file_name")),
        OutputPath = r.GetString(r.GetOrdinal("output_path")),
        FileSizeBytes = r.GetInt64(r.GetOrdinal("file_size_bytes")),
        PageCount = r.GetInt32(r.GetOrdinal("page_count")),
        DocumentTitle = r.GetString(r.GetOrdinal("document_title")),
        RequestingUser = r.GetString(r.GetOrdinal("requesting_user")),
        ProfileId = r.GetString(r.GetOrdinal("profile_id")),
        ProfileNameDisplay = r.GetString(r.GetOrdinal("profile_name_display")),
        PrinterName = r.IsDBNull(r.GetOrdinal("printer_name")) ? "" : r.GetString(r.GetOrdinal("printer_name")),
        Status = Enum.Parse<JobStatus>(r.GetString(r.GetOrdinal("status"))),
        ErrorReason = r.IsDBNull(r.GetOrdinal("error_reason")) ? null : r.GetString(r.GetOrdinal("error_reason")),
    };
}
