using PDFSaver.Core.Models;
using PDFSaver.Core.Processing;
using PDFSaver.Tests.Helpers;
using Xunit;

namespace PDFSaver.Tests;

public sealed class PdfValidatorAndOutputTests
{
    [Fact]
    public void ValidatesValidSingleAndMultiPagePdfs()
    {
        using var scope = new TempTestScope();
        var pdf1 = Path.Combine(scope.RootDir, "one.pdf");
        var pdf5 = Path.Combine(scope.RootDir, "five.pdf");
        File.WriteAllBytes(pdf1, TestPdfFactory.CreateValidPdfBytes(1));
        File.WriteAllBytes(pdf5, TestPdfFactory.CreateValidPdfBytes(5));

        var r1 = scope.Validator.Validate(pdf1);
        var r5 = scope.Validator.Validate(pdf5);

        Assert.True(r1.IsValid);
        Assert.Equal(1, r1.PageCount);
        Assert.True(r5.IsValid);
        Assert.Equal(5, r5.PageCount);
    }

    [Fact]
    public void RejectsEmptyNonPdfAndCorruptFiles()
    {
        using var scope = new TempTestScope();
        var empty = Path.Combine(scope.RootDir, "empty.pdf");
        var nonPdf = Path.Combine(scope.RootDir, "ps.pdf");
        var corrupt = Path.Combine(scope.RootDir, "corrupt.pdf");

        File.WriteAllBytes(empty, Array.Empty<byte>());
        File.WriteAllBytes(nonPdf, "%!PS-Adobe-3.0\n"u8.ToArray());
        File.WriteAllBytes(corrupt, "%PDF-1.7\nnot a valid xref"u8.ToArray());

        Assert.False(scope.Validator.Validate(empty).IsValid);
        Assert.False(scope.Validator.Validate(nonPdf).IsValid);
        Assert.False(scope.Validator.Validate(corrupt).IsValid);
    }

    [Fact]
    public void OutputServiceHandlesAppendOverwriteFailAndMissingFolder()
    {
        using var scope = new TempTestScope();
        var src = Path.Combine(scope.RootDir, "src.pdf");
        File.WriteAllBytes(src, TestPdfFactory.CreateValidPdfBytes(2));

        var profile = scope.ProfileManager.GetActiveProfileSnapshot();
        profile.Naming.Template = "Doc_{doc}";
        profile.Naming.Collision = "append";
        var ctx = new NamingContext(DateTimeOffset.Now, 1, "Same", "u", profile.Name, 2);

        var r1 = scope.OutputService.SavePdf(src, profile, ctx);
        var r2 = scope.OutputService.SavePdf(src, profile, ctx);
        Assert.True(r1.Success);
        Assert.True(r2.Success);
        Assert.Equal("Doc_Same.pdf", Path.GetFileName(r1.FinalPath));
        Assert.Equal("Doc_Same_2.pdf", Path.GetFileName(r2.FinalPath));

        profile.Naming.Collision = "fail";
        var rFail = scope.OutputService.SavePdf(src, profile, ctx);
        Assert.False(rFail.Success);

        profile.Naming.Collision = "overwrite";
        var rOver = scope.OutputService.SavePdf(src, profile, ctx);
        Assert.True(rOver.Success);
        Assert.Equal(r1.FinalPath, rOver.FinalPath);

        profile.Output.Folder = Path.Combine(scope.RootDir, "non-existent-folder");
        var rMissing = scope.OutputService.SavePdf(src, profile, ctx);
        Assert.False(rMissing.Success);
    }
}
