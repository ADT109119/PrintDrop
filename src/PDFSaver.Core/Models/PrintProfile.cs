namespace PDFSaver.Core.Models;

/// <summary>
/// Specification for a standard paper preset and its PWG IPP media keyword.
/// </summary>
public sealed record PaperPresetSpec(string Name, string PwgMediaKeyword, double WidthMm, double HeightMm);

/// <summary>
/// Known paper size presets mapped to RFC 8010 / PWG 5101.1 media keywords.
/// </summary>
public static class PaperPresets
{
    public static readonly IReadOnlyDictionary<string, PaperPresetSpec> All =
        new Dictionary<string, PaperPresetSpec>(StringComparer.OrdinalIgnoreCase)
        {
            ["A4"] = new("A4", "iso_a4_210x297mm", 210, 297),
            ["Letter"] = new("Letter", "na_letter_8.5x11in", 215.9, 279.4),
            ["Legal"] = new("Legal", "na_legal_8.5x14in", 215.9, 355.6),
            ["A5"] = new("A5", "iso_a5_148x210mm", 148, 210),
            ["A3"] = new("A3", "iso_a3_297x420mm", 297, 420),
            ["B5"] = new("B5", "jis_b5_182x257mm", 182, 257),
        };

    public static PaperPresetSpec Resolve(string? preset)
        => !string.IsNullOrWhiteSpace(preset) && All.TryGetValue(preset, out var spec)
            ? spec
            : All["A4"];
}

/// <summary>
/// IPP printer capability defaults advertised to the Windows IPP Class Driver.
/// </summary>
public sealed class IppDefaults
{
    public string PaperPreset { get; set; } = "A4";
    public string Orientation { get; set; } = "auto";
    public int Dpi { get; set; } = 300;
    public string ColorMode { get; set; } = "color";

    public IppDefaults Clone() => new()
    {
        PaperPreset = PaperPreset,
        Orientation = Orientation,
        Dpi = Dpi,
        ColorMode = ColorMode,
    };
}

/// <summary>
/// Target directory settings for saved PDFs.
/// </summary>
public sealed class OutputOptions
{
    public string Folder { get; set; } = "";

    public OutputOptions Clone() => new() { Folder = Folder };
}

/// <summary>
/// Filename generation, collision handling, and Windows path sanitization options.
/// </summary>
public sealed class NamingOptions
{
    public string Template { get; set; } = "{yyyy-MM-dd}_{HHmmss}_{seq:000}_{doc}";
    public string Collision { get; set; } = "append";
    public int MaxPathChars { get; set; } = 200;
    public string Sanitize { get; set; } = "strict";

    public NamingOptions Clone() => new()
    {
        Template = Template,
        Collision = Collision,
        MaxPathChars = MaxPathChars,
        Sanitize = Sanitize,
    };
}

/// <summary>
/// Retention pruning options applied strictly to history-tracked files.
/// </summary>
public sealed class RetentionOptions
{
    public bool Enabled { get; set; } = true;
    public int MaxFiles { get; set; } = 200;
    public int MaxAgeDays { get; set; } = 30;
    public string Mode { get; set; } = "recycle";

    public RetentionOptions Clone() => new()
    {
        Enabled = Enabled,
        MaxFiles = MaxFiles,
        MaxAgeDays = MaxAgeDays,
        Mode = Mode,
    };
}

/// <summary>
/// Print profile keyed by a stable GUID string.
/// </summary>
public sealed class PrintProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string Name { get; set; } = "A4 標準彩色";
    public IppDefaults IppDefaults { get; set; } = new();
    public OutputOptions Output { get; set; } = new();
    public NamingOptions Naming { get; set; } = new();
    public RetentionOptions Retention { get; set; } = new();

    public PrintProfile Clone() => new()
    {
        Id = Id,
        Name = Name,
        IppDefaults = IppDefaults.Clone(),
        Output = Output.Clone(),
        Naming = Naming.Clone(),
        Retention = Retention.Clone(),
    };

    public static PrintProfile CreateDefault(string? outputFolder = null) => new()
    {
        Id = Guid.NewGuid().ToString("D"),
        Name = "A4 標準彩色",
        IppDefaults = new IppDefaults(),
        Output = new OutputOptions
        {
            Folder = outputFolder ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "PDFSaver")
        },
        Naming = new NamingOptions(),
        Retention = new RetentionOptions(),
    };
}
