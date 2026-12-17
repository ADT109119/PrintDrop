using System.Text.Json.Serialization;

namespace PDFSaver.Core.Models;

/// <summary>
/// Configuration for a managed Windows virtual IPP printer endpoint.
/// </summary>
public sealed class VirtualPrinterConfig
{
    public const string DefaultEndpointPath = "/printers/PrintDrop";

    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string Name { get; set; } = "PrintDrop";
    public string Uuid { get; set; } = Guid.NewGuid().ToString("D");
    public string EndpointPath { get; set; } = DefaultEndpointPath;

    /// <summary>
    /// Optional bound PrintProfile GUID. Null or empty follows the currently active profile.
    /// </summary>
    public string? ProfileId { get; set; }

    public VirtualPrinterConfig Clone() => new()
    {
        Id = Id,
        Name = Name,
        Uuid = Uuid,
        EndpointPath = EndpointPath,
        ProfileId = ProfileId,
    };

    public static string CreateEndpointPathForId(string id)
    {
        var hex = new string((id ?? "").Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        if (hex.Length < 8)
            hex = Guid.NewGuid().ToString("N");
        return $"/printers/p-{hex[..Math.Min(12, hex.Length)]}";
    }

    public static string NormalizeEndpointPath(string? endpointPath, string fallbackId)
    {
        var trimmed = (endpointPath ?? "").Trim();
        int qIdx = trimmed.IndexOf('?');
        if (qIdx >= 0) trimmed = trimmed[..qIdx];
        trimmed = trimmed.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(trimmed))
            return CreateEndpointPathForId(fallbackId);
        return trimmed.StartsWith('/') ? trimmed : "/" + trimmed;
    }
}

/// <summary>
/// Global application settings stored in settings.json.
/// </summary>
public sealed class AppSettings
{
    public string ActiveProfileId { get; set; } = "";
    public int ListenPort { get; set; } = 631;
    public string PrinterName { get; set; } = "PrintDrop";
    public string PrinterUuid { get; set; } = "";
    public List<VirtualPrinterConfig> Printers { get; set; } = new();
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
        Printers = Printers?.Select(p => p.Clone()).ToList() ?? new List<VirtualPrinterConfig>(),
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
