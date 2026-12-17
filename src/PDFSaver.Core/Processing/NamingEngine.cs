using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PDFSaver.Core.Models;

namespace PDFSaver.Core.Processing;

/// <summary>
/// Input metadata used to expand naming template tokens.
/// </summary>
public sealed record NamingContext(
    DateTimeOffset LocalTime,
    int Sequence,
    string DocumentTitle,
    string UserName,
    string ProfileName,
    int PageCount,
    string PrinterName = "");

/// <summary>
/// Expands naming templates, sanitizes Windows filenames, and enforces max path limits.
/// </summary>
public static partial class NamingEngine
{
    public const string DefaultTemplate = "{yyyy-MM-dd}_{HHmmss}_{seq:000}";

    private static readonly HashSet<char> InvalidFileChars =
        Path.GetInvalidFileNameChars().Concat(new[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' }).ToHashSet();

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    [GeneratedRegex(@"\{seq(?::(0+))?\}", RegexOptions.CultureInvariant)]
    private static partial Regex SeqRegex();

    public static string RenderFileName(
        NamingContext ctx,
        NamingOptions naming,
        string outputFolder,
        string collisionSuffix = "")
    {
        var template = string.IsNullOrWhiteSpace(naming.Template)
            ? DefaultTemplate
            : naming.Template.Trim();

        bool hasNToken = template.Contains("{n}", StringComparison.Ordinal);

        var dt = ctx.LocalTime;
        string expanded = template
            .Replace("{yyyy-MM-dd}", dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{HHmmss}", dt.ToString("HHmmss", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{yyyy}", dt.ToString("yyyy", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{MM}", dt.ToString("MM", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{dd}", dt.ToString("dd", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{HH}", dt.ToString("HH", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{mm}", dt.ToString("mm", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{ss}", dt.ToString("ss", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{datetime}", dt.ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{doc}", string.IsNullOrWhiteSpace(ctx.DocumentTitle) ? "Document" : ctx.DocumentTitle, StringComparison.Ordinal)
            .Replace("{user}", string.IsNullOrWhiteSpace(ctx.UserName) ? "User" : ctx.UserName, StringComparison.Ordinal)
            .Replace("{profile}", string.IsNullOrWhiteSpace(ctx.ProfileName) ? "Default" : ctx.ProfileName, StringComparison.Ordinal)
            .Replace("{printer}", string.IsNullOrWhiteSpace(ctx.PrinterName) ? "PrintDrop" : ctx.PrinterName, StringComparison.Ordinal)
            .Replace("{pages}", ctx.PageCount.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{n}", collisionSuffix, StringComparison.Ordinal);

        expanded = SeqRegex().Replace(expanded, m =>
        {
            var pad = m.Groups[1].Success ? m.Groups[1].Value.Length : 1;
            return ctx.Sequence.ToString(CultureInfo.InvariantCulture).PadLeft(pad, '0');
        });

        // Strip trailing .pdf if the user already wrote it in template
        if (expanded.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            expanded = expanded[..^4];

        string stem = SanitizeFileNameStem(expanded, strict: !string.Equals(naming.Sanitize, "basic", StringComparison.OrdinalIgnoreCase));
        if (!hasNToken && !string.IsNullOrEmpty(collisionSuffix))
            stem += SanitizeFileNameStem(collisionSuffix, strict: false);

        stem = TruncateStemForMaxPath(stem, outputFolder, naming.MaxPathChars, hasNToken ? "" : collisionSuffix);
        return stem + ".pdf";
    }

    public static string RenderPreview(NamingOptions naming, PrintProfile profile, string? sampleDoc = null, string? samplePrinter = null)
    {
        var ctx = new NamingContext(
            DateTimeOffset.Now,
            1,
            string.IsNullOrWhiteSpace(sampleDoc) ? "Sample Document" : sampleDoc,
            Environment.UserName,
            profile.Name,
            3,
            string.IsNullOrWhiteSpace(samplePrinter) ? "PrintDrop" : samplePrinter);
        return RenderFileName(ctx, naming, profile.Output.Folder);
    }

    public static string SanitizeFileNameStem(string raw, bool strict = true)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "Document";

        var sb = new StringBuilder(raw.Length);
        foreach (char ch in raw)
        {
            if (ch < 0x20 || ch == 0x7F || InvalidFileChars.Contains(ch))
                sb.Append('_');
            else
                sb.Append(ch);
        }

        string cleaned = sb.ToString().Trim().TrimEnd('.', ' ');
        if (strict)
        {
            while (cleaned.Contains("__", StringComparison.Ordinal))
                cleaned = cleaned.Replace("__", "_", StringComparison.Ordinal);
            cleaned = cleaned.Trim('_');
        }

        if (string.IsNullOrWhiteSpace(cleaned))
            cleaned = "Document";

        if (ReservedDeviceNames.Contains(cleaned))
            cleaned = "_" + cleaned;

        return cleaned;
    }

    private static string TruncateStemForMaxPath(string stem, string outputFolder, int maxPathChars, string protectedSuffix)
    {
        if (maxPathChars <= 0)
            return stem;

        const string ext = ".pdf";
        int folderOverhead = string.IsNullOrEmpty(outputFolder) ? 0 : outputFolder.TrimEnd('\\', '/').Length + 1;
        int allowedStemChars = maxPathChars - folderOverhead - ext.Length;
        if (allowedStemChars < 8)
            allowedStemChars = 8; // Always keep a minimal readable filename stem

        if (stem.Length <= allowedStemChars)
            return stem;

        if (!string.IsNullOrEmpty(protectedSuffix) && stem.EndsWith(protectedSuffix, StringComparison.Ordinal) && allowedStemChars > protectedSuffix.Length + 1)
        {
            int bodyMax = allowedStemChars - protectedSuffix.Length;
            var body = stem[..bodyMax].TrimEnd('.', ' ', '_');
            if (body.Length == 0) body = "Doc";
            return body + protectedSuffix;
        }

        var truncated = stem[..allowedStemChars].TrimEnd('.', ' ', '_');
        return string.IsNullOrEmpty(truncated) ? "Document" : truncated;
    }
}
