using System.Text.Json.Serialization;

namespace PDFSaver.Core.Models;

/// <summary>
/// Global application settings stored in settings.json.
/// </summary>
public sealed class AppSettings
{
    public string ActiveProfileId { get; set; } = "";
    public int ListenPort { get; set; } = 631;
    public string PrinterName { get; set; } = "PrintDrop";
    public string PrinterUuid { get; set; } = "";
    public bool AutostartEnabled { get; set; } = true;
    public int MaxJobSizeMb { get; set; } = 100;
    public int ReceiveIdleTimeoutSeconds { get; set; } = 60;
    public int ReceiveTotalTimeoutSeconds { get; set; } = 600;
    public int FailedRetentionDays { get; set; } = 30;
    public int FailedMaxFiles { get; set; } = 500;
    public bool ShowBalloonNotifications { get; set; } = true;
    public string? WorkRootOverride { get; set; }
    public RetentionOptions FallbackRetention { get; set; } = new() { Enabled = false };

    public AppSettings Clone() => new()
    {
        ActiveProfileId = ActiveProfileId,
        ListenPort = ListenPort,
        PrinterName = PrinterName,
        PrinterUuid = PrinterUuid,
        AutostartEnabled = AutostartEnabled,
        MaxJobSizeMb = MaxJobSizeMb,
        ReceiveIdleTimeoutSeconds = ReceiveIdleTimeoutSeconds,
        ReceiveTotalTimeoutSeconds = ReceiveTotalTimeoutSeconds,
        FailedRetentionDays = FailedRetentionDays,
        FailedMaxFiles = FailedMaxFiles,
        ShowBalloonNotifications = ShowBalloonNotifications,
        WorkRootOverride = WorkRootOverride,
        FallbackRetention = FallbackRetention.Clone(),
    };
}

/// <summary>
/// Portable settings bundle for export and import.
/// </summary>
public sealed class SettingsBundle
{
    public int SchemaVersion { get; set; } = 4;
    public DateTimeOffset ExportedUtc { get; set; } = DateTimeOffset.UtcNow;
    public AppSettings Settings { get; set; } = new();
    public List<PrintProfile> Profiles { get; set; } = new();
}
