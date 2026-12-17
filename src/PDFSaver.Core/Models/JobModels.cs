namespace PDFSaver.Core.Models;

/// <summary>
/// Lifecycle status for print jobs and history rows.
/// </summary>
public enum JobStatus
{
    Received,
    Validated,
    Saved,
    Failed,
    Cancelled,
    Purged,
    PurgedExternal
}

/// <summary>
/// Structured metadata extracted directly from IPP Validate-Job / Create-Job / Print-Job attributes.
/// </summary>
public sealed record IppJobMetadata(
    int IppJobId,
    string DocumentName,
    string RequestingUser,
    string DocumentFormat,
    string? Media,
    int? OrientationRequested,
    string? PrintColorMode);

/// <summary>
/// Persistent job state-machine record stored in SQLite jobs table.
/// </summary>
public sealed class JobRecord
{
    public string Id { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
    public JobStatus Status { get; set; }
    public string TempPdfPath { get; set; } = "";
    public string ProfileSnapshotJson { get; set; } = "";
    public string ProfileId { get; set; } = "";
    public string ProfileNameDisplay { get; set; } = "";
    public string PrinterName { get; set; } = "";
    public string DocumentTitle { get; set; } = "";
    public string RequestingUser { get; set; } = "";
    public int PageCount { get; set; }
    public long FileSizeBytes { get; set; }
    public string? OutputPath { get; set; }
    public string? ErrorReason { get; set; }
}

/// <summary>
/// User-visible history row stored in SQLite history table.
/// </summary>
public sealed class HistoryEntry
{
    public string Id { get; set; } = "";
    public string JobId { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
    public string FileName { get; set; } = "";
    public string OutputPath { get; set; } = "";
    public long FileSizeBytes { get; set; }
    public int PageCount { get; set; }
    public string DocumentTitle { get; set; } = "";
    public string RequestingUser { get; set; } = "";
    public string ProfileId { get; set; } = "";
    public string ProfileNameDisplay { get; set; } = "";
    public string PrinterName { get; set; } = "";
    public JobStatus Status { get; set; }
    public string? ErrorReason { get; set; }
}

/// <summary>
/// Result of validating a received PDF file with PdfPig.
/// </summary>
public sealed record PdfValidationResult(
    bool IsValid,
    int PageCount,
    long FileSizeBytes,
    string? ErrorReason = null);
