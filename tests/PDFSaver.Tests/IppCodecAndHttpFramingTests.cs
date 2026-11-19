using System.Text;
using PDFSaver.Core.Ipp;
using PDFSaver.Core.Models;
using Xunit;

namespace PDFSaver.Tests;

public sealed class IppCodecAndHttpFramingTests
{
    [Fact]
    public async Task CodecRoundTripsRequestAndReflectsActiveProfileInPrinterAttributes()
    {
        var profile = new PrintProfile
        {
            Id = Guid.NewGuid().ToString("D"),
            Name = "Letter Mono",
            IppDefaults = new IppDefaults
            {
                PaperPreset = "Letter",
                ColorMode = "gray",
                Dpi = 600,
                Orientation = "landscape",
            }
        };

        var attrs = IppCodec.BuildPrinterAttributes(
            631, "/printers/PDFSaver", "PDF-Saver", "ipp://localhost:631/printers/PDFSaver",
            profile, "11111111-2222-3333-4444-555555555555", 0, 42);
        var respBytes = IppCodec.BuildResponse(2, 0, 99, IppCodec.StatusOk,
            extraGroupTag: IppCodec.GroupPrinter, extraGroupAttrs: attrs);

        await using var ms = new MemoryStream(respBytes);
        var parsed = await IppCodec.ReadRequestHeaderAsync(ms, CancellationToken.None);

        Assert.Equal(2, parsed.VersionMajor);
        Assert.Equal(0, parsed.VersionMinor);
        Assert.Equal(IppCodec.StatusOk, parsed.OperationId);
        Assert.Equal(99, parsed.RequestId);
        Assert.Equal("na_letter_8.5x11in", parsed.GetString("media-default"));
        Assert.Equal("monochrome", parsed.GetString("print-color-mode-default"));
        Assert.Equal(4, parsed.GetInt("orientation-requested-default"));
        Assert.Equal("ipp://localhost:631/printers/PDFSaver", parsed.GetString("printer-uri-supported"));
        Assert.Equal("urn:uuid:11111111-2222-3333-4444-555555555555", parsed.GetString("printer-uuid"));
    }

    [Fact]
    public async Task CustomPaperProfileReflectedInIppAttributes()
    {
        var profile = new PrintProfile
        {
            Id = Guid.NewGuid().ToString("D"),
            Name = "Custom Ticket",
            IppDefaults = new IppDefaults
            {
                PaperPreset = PaperPresets.CustomName,
                CustomWidthMm = 100.5,
                CustomHeightMm = 150.0,
            }
        };

        var attrs = IppCodec.BuildPrinterAttributes(
            631, "/printers/PDFSaver", "PDF-Saver", null,
            profile, "11111111-2222-3333-4444-555555555555", 0, 10);
        var respBytes = IppCodec.BuildResponse(2, 0, 77, IppCodec.StatusOk,
            extraGroupTag: IppCodec.GroupPrinter, extraGroupAttrs: attrs);

        await using var ms = new MemoryStream(respBytes);
        var parsed = await IppCodec.ReadRequestHeaderAsync(ms, CancellationToken.None);

        var supported = parsed.Attributes
            .Where(a => a.Name == "media-supported")
            .Select(a => a.StringValue)
            .ToList();

        Assert.Equal("custom_profile_100.5x150mm", parsed.GetString("media-default"));
        Assert.Contains("custom_profile_100.5x150mm", supported);
        Assert.Contains("custom_min_10x10mm", supported);
        Assert.Contains("custom_max_5000x5000mm", supported);
    }

    [Fact]
    public async Task Http11FramingDecodesChunkedStreamAndEnforcesMaxSize()
    {
        const string rawHttp =
            "POST /printers/PDFSaver HTTP/1.1\r\n" +
            "Host: localhost:631\r\n" +
            "Transfer-Encoding: chunked\r\n" +
            "Expect: 100-continue\r\n\r\n" +
            "5\r\nHello\r\n" +
            "6\r\n World\r\n" +
            "0\r\n\r\n";

        await using var ms = new MemoryStream(Encoding.ASCII.GetBytes(rawHttp));
        var reader = new Http11Framing.BufferedReader(ms);
        var header = await Http11Framing.ReadHeaderAsync(reader, CancellationToken.None);

        Assert.NotNull(header);
        Assert.True(header.IsChunked);
        Assert.True(header.ExpectContinue);

        await using var bodyStream = Http11Framing.CreateBodyStream(reader, header, maxBytes: 100);
        using var outMs = new MemoryStream();
        await bodyStream.CopyToAsync(outMs);
        Assert.Equal("Hello World", Encoding.ASCII.GetString(outMs.ToArray()));

        // Enforce size limit
        await using var msTooBig = new MemoryStream(Encoding.ASCII.GetBytes(rawHttp));
        var reader2 = new Http11Framing.BufferedReader(msTooBig);
        var hdr2 = await Http11Framing.ReadHeaderAsync(reader2, CancellationToken.None);
        await using var limitedStream = Http11Framing.CreateBodyStream(reader2, hdr2!, maxBytes: 8);
        await Assert.ThrowsAsync<PayloadTooLargeException>(async () => await limitedStream.CopyToAsync(Stream.Null));
    }
}
