using PDFSaver.Core.Models;

namespace PDFSaver.Core.Processing;

public sealed record OutputSaveResult(bool Success, string? FinalPath, string? ErrorReason = null, long? FinalSizeBytes = null);

/// <summary>
/// Resolves naming collisions and writes validated PDFs atomically into the target profile folder.
/// </summary>
public sealed class OutputService
{
    public OutputSaveResult SavePdf(
        string sourcePdfPath,
        PrintProfile profile,
        NamingContext namingContext)
    {
        if (!File.Exists(sourcePdfPath))
            return new OutputSaveResult(false, null, "Source PDF file is missing.");

        var folder = profile.Output.Folder;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            return new OutputSaveResult(false, null, $"Output folder does not exist: '{folder}'.");

        string collisionMode = string.IsNullOrWhiteSpace(profile.Naming.Collision)
            ? "append"
            : profile.Naming.Collision.Trim().ToLowerInvariant();

        string? finalPath = ResolveTargetPath(profile.Naming, namingContext, folder, collisionMode, out string? resolveError);
        if (finalPath == null)
            return new OutputSaveResult(false, null, resolveError);

        var tempDestPath = Path.Combine(folder, $".{Guid.NewGuid():N}.tmp");
        try
        {
            if (PdfGeometryService.NeedsTransform(profile))
                PdfGeometryService.TransformToFile(sourcePdfPath, tempDestPath, profile);
            else
                File.Copy(sourcePdfPath, tempDestPath, overwrite: true);

            long finalSizeBytes = new FileInfo(tempDestPath).Length;
            File.Move(tempDestPath, finalPath, overwrite: collisionMode == "overwrite");
            return new OutputSaveResult(true, finalPath, FinalSizeBytes: finalSizeBytes);
        }
        catch (Exception ex)
        {
            return new OutputSaveResult(false, null, $"Failed writing output PDF: {ex.Message}");
        }
        finally
        {
            if (File.Exists(tempDestPath))
            {
                try { File.Delete(tempDestPath); } catch { }
            }
        }
    }

    private static string? ResolveTargetPath(
        NamingOptions naming,
        NamingContext ctx,
        string folder,
        string collisionMode,
        out string? error)
    {
        error = null;
        string initialFileName = NamingEngine.RenderFileName(ctx, naming, folder, "");
        string initialPath = Path.Combine(folder, initialFileName);

        if (collisionMode == "overwrite")
            return initialPath;

        if (!File.Exists(initialPath))
            return initialPath;

        if (collisionMode == "fail")
        {
            error = $"Target file already exists and collision policy is 'fail': {initialPath}";
            return null;
        }

        // Default: append _2, _3, ...
        for (int n = 2; n <= 9999; n++)
        {
            string candidateName = NamingEngine.RenderFileName(ctx, naming, folder, $"_{n}");
            string candidatePath = Path.Combine(folder, candidateName);
            if (!File.Exists(candidatePath))
                return candidatePath;
        }

        error = "Exceeded maximum collision suffix attempts (9999).";
        return null;
    }
}
