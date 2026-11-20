using System.Globalization;
using System.Text;
using PDFSaver.Core.Models;

namespace PDFSaver.Core.Ipp;

public sealed record IppAttribute(byte Tag, string Name, byte[] Value);

public sealed record IppParsedAttribute(byte GroupTag, string Name, string StringValue, int? IntValue);

public sealed record IppRequest(
    byte VersionMajor,
    byte VersionMinor,
    ushort OperationId,
    int RequestId,
    IReadOnlyList<IppParsedAttribute> Attributes)
{
    public string? GetString(string name)
        => Attributes.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.Ordinal))?.StringValue;

    public int? GetInt(string name)
        => Attributes.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.Ordinal))?.IntValue;
}

/// <summary>
/// RFC 8010/8011 IPP binary protocol codec.
/// </summary>
public static class IppCodec
{
    public const ushort OpPrintJob = 0x0002;
    public const ushort OpValidateJob = 0x0004;
    public const ushort OpCreateJob = 0x0005;
    public const ushort OpSendDocument = 0x0006;
    public const ushort OpCancelJob = 0x0008;
    public const ushort OpGetJobAttributes = 0x0009;
    public const ushort OpGetJobs = 0x000A;
    public const ushort OpGetPrinterAttributes = 0x000B;

    public const ushort StatusOk = 0x0000;
    public const ushort StatusBadRequest = 0x0400;
    public const ushort StatusNotFound = 0x0406;
    public const ushort StatusRequestTooLong = 0x0408;
    public const ushort StatusDocumentFormatNotSupported = 0x040A;
    public const ushort StatusOperationNotSupported = 0x0501;

    public const byte GroupOperation = 0x01;
    public const byte GroupJob = 0x02;
    public const byte GroupEnd = 0x03;
    public const byte GroupPrinter = 0x04;

    public static IppAttribute Text(string n, string v) => new(0x41, n, Encoding.UTF8.GetBytes(v));
    public static IppAttribute Name(string n, string v) => new(0x42, n, Encoding.UTF8.GetBytes(v));
    public static IppAttribute Keyword(string n, string v) => new(0x44, n, Encoding.UTF8.GetBytes(v));
    public static IppAttribute Uri(string n, string v) => new(0x45, n, Encoding.UTF8.GetBytes(v));
    public static IppAttribute Charset(string n, string v) => new(0x47, n, Encoding.UTF8.GetBytes(v));
    public static IppAttribute NaturalLanguage(string n, string v) => new(0x48, n, Encoding.UTF8.GetBytes(v));
    public static IppAttribute MimeMediaType(string n, string v) => new(0x49, n, Encoding.UTF8.GetBytes(v));
    public static IppAttribute Int(string n, int v) => new(0x21, n, Be(v));
    public static IppAttribute Bool(string n, bool v) => new(0x22, n, new[] { (byte)(v ? 1 : 0) });
    public static IppAttribute Enum(string n, int v) => new(0x23, n, Be(v));
    public static IppAttribute Resolution(string n, int xDpi, int yDpi)
        => new(0x32, n, Be(xDpi).Concat(Be(yDpi)).Concat(new[] { (byte)3 }).ToArray());
    public static IppAttribute RangeOfInt(string n, int min, int max)
        => new(0x33, n, Be(min).Concat(Be(max)).ToArray());

    private static byte[] Be(int v) => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };

    /// <summary>
    /// Reads the 8-byte IPP header and attributes directly from <paramref name="bodyStream"/>,
    /// stopping immediately after the 0x03 end-of-attributes tag so remaining bytes are the raw document stream.
    /// </summary>
    public static async Task<IppRequest> ReadRequestHeaderAsync(Stream bodyStream, CancellationToken ct)
    {
        var hdr = new byte[8];
        await bodyStream.ReadExactlyAsync(hdr, ct);

        byte verMaj = hdr[0];
        byte verMin = hdr[1];
        ushort op = (ushort)((hdr[2] << 8) | hdr[3]);
        int reqId = ReadInt32BE(hdr, 4);

        var attrs = new List<IppParsedAttribute>();
        byte currentGroup = 0x00;
        string lastName = "";
        var tagBuf = new byte[1];
        var lenBuf = new byte[2];

        while (true)
        {
            int n = await bodyStream.ReadAsync(tagBuf, ct);
            if (n == 0)
                throw new InvalidDataException("Unexpected EOF while reading IPP attributes.");

            byte tag = tagBuf[0];
            if (tag == GroupEnd)
                break;

            if (tag <= 0x0F)
            {
                currentGroup = tag;
                lastName = "";
                continue;
            }

            await bodyStream.ReadExactlyAsync(lenBuf, ct);
            ushort nameLen = (ushort)((lenBuf[0] << 8) | lenBuf[1]);
            string name;
            if (nameLen > 0)
            {
                var nameBytes = new byte[nameLen];
                await bodyStream.ReadExactlyAsync(nameBytes, ct);
                name = Encoding.UTF8.GetString(nameBytes);
                lastName = name;
            }
            else
            {
                name = lastName;
            }

            await bodyStream.ReadExactlyAsync(lenBuf, ct);
            ushort valLen = (ushort)((lenBuf[0] << 8) | lenBuf[1]);
            var valBytes = valLen > 0 ? new byte[valLen] : Array.Empty<byte>();
            if (valLen > 0)
                await bodyStream.ReadExactlyAsync(valBytes, ct);

            var (strVal, intVal) = DecodeValue(tag, valBytes);
            attrs.Add(new IppParsedAttribute(currentGroup, name, strVal, intVal));
        }

        return new IppRequest(verMaj, verMin, op, reqId, attrs);
    }

    public static byte[] BuildResponse(
        byte verMaj,
        byte verMin,
        int requestId,
        ushort statusCode,
        IReadOnlyList<IppAttribute>? extraOpAttrs = null,
        byte extraGroupTag = 0,
        IReadOnlyList<IppAttribute>? extraGroupAttrs = null)
    {
        var o = new MemoryStream();
        void W16(ushort v) { o.WriteByte((byte)(v >> 8)); o.WriteByte((byte)v); }
        void W32(int v)
        {
            o.WriteByte((byte)(v >> 24));
            o.WriteByte((byte)(v >> 16));
            o.WriteByte((byte)(v >> 8));
            o.WriteByte((byte)v);
        }

        void WriteGroup(byte groupTag, IEnumerable<IppAttribute> groupAttrs)
        {
            o.WriteByte(groupTag);
            string lastName = "";
            foreach (var at in groupAttrs)
            {
                o.WriteByte(at.Tag);
                var nb = (at.Name == lastName && at.Name.Length > 0)
                    ? Array.Empty<byte>()
                    : Encoding.UTF8.GetBytes(at.Name);
                W16((ushort)nb.Length);
                o.Write(nb);
                W16((ushort)at.Value.Length);
                o.Write(at.Value);
                lastName = at.Name;
            }
        }

        o.WriteByte(verMaj == 0 ? (byte)2 : verMaj);
        o.WriteByte(verMaj == 0 ? (byte)0 : verMin);
        W16(statusCode);
        W32(requestId);

        var opAttrs = new List<IppAttribute>
        {
            Charset("attributes-charset", "utf-8"),
            NaturalLanguage("attributes-natural-language", "en-us"),
        };
        if (extraOpAttrs != null)
            opAttrs.AddRange(extraOpAttrs);

        WriteGroup(GroupOperation, opAttrs);

        if (extraGroupTag != 0 && extraGroupAttrs != null && extraGroupAttrs.Count > 0)
            WriteGroup(extraGroupTag, extraGroupAttrs);

        o.WriteByte(GroupEnd);
        return o.ToArray();
    }

    public static List<IppAttribute> BuildPrinterAttributes(
        int port,
        string printerPath,
        string printerName,
        string? requestedPrinterUri,
        PrintProfile activeProfile,
        string printerUuid,
        int queuedJobCount,
        int uptimeSeconds)
    {
        var scheme = !string.IsNullOrEmpty(requestedPrinterUri) &&
                     requestedPrinterUri.StartsWith("ipp://", StringComparison.OrdinalIgnoreCase)
            ? "ipp"
            : "http";
        var normalizedPath = printerPath.StartsWith('/') ? printerPath : "/" + printerPath;
        var uri = $"{scheme}://localhost:{port}{normalizedPath}";

        var paperSpec = PaperPresets.Resolve(activeProfile.IppDefaults);
        string colorMode = string.Equals(activeProfile.IppDefaults.ColorMode, "gray", StringComparison.OrdinalIgnoreCase)
            ? "monochrome"
            : "color";
        int dpi = activeProfile.IppDefaults.Dpi is >= 72 and <= 2400 ? activeProfile.IppDefaults.Dpi : 300;
        int orientation = string.Equals(activeProfile.IppDefaults.Orientation, "landscape", StringComparison.OrdinalIgnoreCase)
            ? 4
            : 3;

        var attrs = new List<IppAttribute>
        {
            Uri("printer-uri-supported", uri),
            Uri("printer-uuid", $"urn:uuid:{printerUuid}"),
            Text("printer-device-id", $"MFG:PrintDrop;MDL:{printerName};CMD:PDF,PWGRaster;CLS:PRINTER;DES:PrintDrop Virtual IPP Printer;"),
            Name("printer-dns-sd-name", printerName),
            Text("printer-location", "Local"),
            Uri("printer-more-info", $"http://localhost:{port}/"),
            Name("printer-firmware-name", "PrintDrop"),
            Text("printer-firmware-string-version", "4.0"),
            Text("mopria-certified", "1.3"),
            Keyword("uri-security-supported", "none"),
            Keyword("uri-authentication-supported", "none"),
            Name("printer-name", printerName),
            Text("printer-info", "PrintDrop IPP 2.0"),
            Text("printer-make-and-model", "PrintDrop Virtual Printer 4.0"),
            Enum("printer-state", 3),
            Keyword("printer-state-reasons", "none"),
            Keyword("ipp-versions-supported", "2.0"),
            Keyword("ipp-versions-supported", "1.1"),
            Keyword("ipp-versions-supported", "1.0"),
            Charset("charset-configured", "utf-8"),
            Charset("charset-supported", "utf-8"),
            NaturalLanguage("natural-language-configured", "en-us"),
            NaturalLanguage("generated-natural-language-supported", "en-us"),
            MimeMediaType("document-format-default", "application/pdf"),
            MimeMediaType("document-format-preferred", "application/pdf"),
            MimeMediaType("document-format-supported", "application/pdf"),
            MimeMediaType("document-format-supported", "image/pwg-raster"),
            MimeMediaType("document-format-supported", "application/octet-stream"),
            Keyword("pdf-versions-supported", "adobe-1.7"),
            Keyword("pdf-versions-supported", "iso-32000-1_2008"),
            Bool("printer-is-accepting-jobs", true),
            Int("queued-job-count", Math.Max(0, queuedJobCount)),
            Keyword("pdl-override-supported", "attempted"),
            Bool("color-supported", true),
            Keyword("compression-supported", "none"),
            Int("printer-up-time", Math.Max(1, uptimeSeconds)),
            Bool("multiple-document-jobs-supported", false),
            Keyword("media-type-supported", "stationery"),
        };

        foreach (var preset in PaperPresets.All.Values)
            attrs.Add(Keyword("media-supported", preset.PwgMediaKeyword));

        attrs.Add(Keyword("media-supported", "custom_min_10x10mm"));
        attrs.Add(Keyword("media-supported", "custom_max_5000x5000mm"));
        if (PaperPresets.IsCustom(activeProfile.IppDefaults.PaperPreset))
            attrs.Add(Keyword("media-supported", paperSpec.PwgMediaKeyword));

        attrs.Add(Keyword("media-default", paperSpec.PwgMediaKeyword));
        attrs.Add(Keyword("media-ready", paperSpec.PwgMediaKeyword));
        attrs.Add(Int("media-top-margin-supported", 0));
        attrs.Add(Int("media-bottom-margin-supported", 0));
        attrs.Add(Int("media-left-margin-supported", 0));
        attrs.Add(Int("media-right-margin-supported", 0));

        attrs.Add(Keyword("print-color-mode-default", colorMode));
        attrs.Add(Keyword("print-color-mode-supported", "color"));
        attrs.Add(Keyword("print-color-mode-supported", "monochrome"));

        attrs.Add(Keyword("sides-default", "one-sided"));
        attrs.Add(Keyword("sides-supported", "one-sided"));
        attrs.Add(Int("copies-default", 1));
        attrs.Add(RangeOfInt("copies-supported", 1, 99));

        attrs.Add(Enum("orientation-requested-default", orientation));
        attrs.Add(Enum("orientation-requested-supported", 3));
        attrs.Add(Enum("orientation-requested-supported", 4));

        attrs.Add(Resolution("printer-resolution-default", dpi, dpi));
        var supportedDpis = new[] { 150, 300, 600, dpi }.Distinct().OrderBy(d => d);
        foreach (var d in supportedDpis)
            attrs.Add(Resolution("printer-resolution-supported", d, d));

        attrs.Add(Enum("print-quality-default", 4));
        attrs.Add(Enum("print-quality-supported", 3));
        attrs.Add(Enum("print-quality-supported", 4));
        attrs.Add(Enum("print-quality-supported", 5));

        attrs.Add(Resolution("pwg-raster-document-resolution-supported", 300, 300));
        attrs.Add(Keyword("pwg-raster-document-type-supported", "srgb_8"));
        attrs.Add(Keyword("pwg-raster-document-type-supported", "sgray_8"));
        attrs.Add(Keyword("pwg-raster-document-sheet-back", "normal"));

        foreach (var op in new[] { 2, 4, 5, 6, 8, 9, 10, 11 })
            attrs.Add(Enum("operations-supported", op));

        return attrs;
    }

    public static List<IppAttribute> BuildJobAttributes(int port, string printerPath, int jobId, int jobState, string jobName)
    {
        var normalizedPath = printerPath.StartsWith('/') ? printerPath : "/" + printerPath;
        string reason = jobState switch
        {
            9 => "job-completed-successfully",
            7 => "job-canceled-by-user",
            8 => "aborted-by-system",
            _ => "none"
        };

        return new List<IppAttribute>
        {
            Uri("job-uri", $"http://localhost:{port}/jobs/{jobId}"),
            Int("job-id", jobId),
            Uri("job-printer-uri", $"http://localhost:{port}{normalizedPath}"),
            Name("job-name", jobName),
            Enum("job-state", jobState),
            Keyword("job-state-reasons", reason),
        };
    }

    private static (string StringVal, int? IntVal) DecodeValue(byte tag, byte[] val)
    {
        switch (tag)
        {
            case 0x21 or 0x23 when val.Length == 4:
            {
                int i = ReadInt32BE(val, 0);
                return (i.ToString(CultureInfo.InvariantCulture), i);
            }
            case 0x22:
            {
                bool b = val.Length > 0 && val[0] != 0;
                return (b.ToString(), null);
            }
            case >= 0x41 and <= 0x49:
                return (Encoding.UTF8.GetString(val), null);
            case 0x35 or 0x36 when val.Length >= 4:
            {
                int langLen = (val[0] << 8) | val[1];
                int textStart = 2 + langLen + 2;
                if (2 + langLen + 1 < val.Length)
                {
                    int textLen = (val[2 + langLen] << 8) | val[2 + langLen + 1];
                    if (textStart + textLen <= val.Length)
                        return (Encoding.UTF8.GetString(val, textStart, textLen), null);
                }
                return (BitConverter.ToString(val), null);
            }
            default:
                return (BitConverter.ToString(val), null);
        }
    }

    private static int ReadInt32BE(byte[] b, int offset)
        => (b[offset] << 24) | (b[offset + 1] << 16) | (b[offset + 2] << 8) | b[offset + 3];
}
