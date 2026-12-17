using PDFSaver.Core.Models;
using PDFSaver.Core.Processing;
using Xunit;

namespace PDFSaver.Tests;

public sealed class NamingEngineTests
{
    private static readonly DateTimeOffset FixedTime = new(2026, 11, 19, 14, 5, 9, TimeSpan.FromHours(8));

    [Fact]
    public void ExpandsAllSupportedTokensCorrectly()
    {
        var ctx = new NamingContext(FixedTime, 7, "Quarterly Report", "alice", "A4 彩色", 12);
        var naming = new NamingOptions
        {
            Template = "{yyyy}-{MM}-{dd}_{HH}{mm}{ss}_{datetime}_{seq:000}_{seq:00000}_{doc}_{user}_{profile}_{pages}p{n}"
        };

        var file = NamingEngine.RenderFileName(ctx, naming, @"D:\Out", "_2");
        Assert.Equal("2026-11-19_140509_2026-11-19_140509_007_00007_Quarterly Report_alice_A4 彩色_12p_2.pdf", file);
    }

    [Fact]
    public void EmptyTemplateFallsBackToDefault()
    {
        var ctx = new NamingContext(FixedTime, 4, "Ignored", "u", "p", 1);
        var naming = new NamingOptions { Template = "   " };

        var file = NamingEngine.RenderFileName(ctx, naming, @"D:\Out");
        Assert.Equal("2026-11-19_140509_004.pdf", file);
    }

    [Theory]
    [InlineData("a<b>c:d\"e/f\\g|h?i*j", "a_b_c_d_e_f_g_h_i_j.pdf")]
    [InlineData("TrailingDots...   ", "TrailingDots.pdf")]
    [InlineData("CON", "_CON.pdf")]
    [InlineData("nul", "_nul.pdf")]
    [InlineData("COM1", "_COM1.pdf")]
    [InlineData("LPT9", "_LPT9.pdf")]
    public void SanitizesIllegalCharactersAndReservedDeviceNames(string docTitle, string expected)
    {
        var ctx = new NamingContext(FixedTime, 1, docTitle, "u", "p", 1);
        var naming = new NamingOptions { Template = "{doc}", Sanitize = "strict" };

        var file = NamingEngine.RenderFileName(ctx, naming, @"D:\Out");
        Assert.Equal(expected, file);
    }

    [Fact]
    public void EnforcesMaxPathCharsWhilePreservingExtensionAndCollisionSuffix()
    {
        var folder = @"D:\VeryLongFolderName\Subfolder";
        var longDoc = new string('A', 220);
        var ctx = new NamingContext(FixedTime, 1, longDoc, "u", "p", 1);
        var naming = new NamingOptions { Template = "{doc}", MaxPathChars = 80 };

        var file = NamingEngine.RenderFileName(ctx, naming, folder, "_3");
        var fullPath = Path.Combine(folder, file);

        Assert.True(fullPath.Length <= 80, $"Expected <= 80 chars, got {fullPath.Length}: {fullPath}");
        Assert.EndsWith("_3.pdf", file, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderPreviewReturnsValidPdfFileName()
    {
        var profile = PrintProfile.CreateDefault(@"D:\Out");
        var preview = NamingEngine.RenderPreview(profile.Naming, profile, "Budget:2026");

        Assert.EndsWith("_001_Budget_2026.pdf", preview, StringComparison.Ordinal);
    }

    [Fact]
    public void ExpandsPrinterTokenWithSanitizationAndFallback()
    {
        var naming = new NamingOptions { Template = "{printer}_{doc}", Sanitize = "strict" };

        var ctx = new NamingContext(FixedTime, 1, "Receipt", "alice", "Default", 1, "HP/Office:Jet");
        Assert.Equal("HP_Office_Jet_Receipt.pdf", NamingEngine.RenderFileName(ctx, naming, @"D:\Out"));

        var emptyPrinterCtx = new NamingContext(FixedTime, 1, "Receipt", "alice", "Default", 1, "");
        Assert.Equal("PrintDrop_Receipt.pdf", NamingEngine.RenderFileName(emptyPrinterCtx, naming, @"D:\Out"));

        var profile = PrintProfile.CreateDefault(@"D:\Out");
        profile.Naming.Template = "{printer}_{doc}";
        var preview = NamingEngine.RenderPreview(profile.Naming, profile, "Inv01", "EPSON LQ-310");
        Assert.Equal("EPSON LQ-310_Inv01.pdf", preview);
    }
}
