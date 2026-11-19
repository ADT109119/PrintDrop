using System.Globalization;
using System.Net;
using System.Text;

namespace SpikeRunner;

public static class IppServer
{
    record Attr(byte Tag, string Name, byte[] Value);

    static Attr Text(string n, string v) => new(0x41, n, Encoding.UTF8.GetBytes(v));
    static Attr Name(string n, string v) => new(0x42, n, Encoding.UTF8.GetBytes(v));
    static Attr Keyword(string n, string v) => new(0x44, n, Encoding.UTF8.GetBytes(v));
    static Attr Uri(string n, string v) => new(0x45, n, Encoding.UTF8.GetBytes(v));
    static Attr Charset(string n, string v) => new(0x47, n, Encoding.UTF8.GetBytes(v));
    static Attr NaturalLanguage(string n, string v) => new(0x48, n, Encoding.UTF8.GetBytes(v));
    static Attr MimeMediaType(string n, string v) => new(0x49, n, Encoding.UTF8.GetBytes(v));
    static Attr Int(string n, int v) => new(0x21, n, Be(v));
    static Attr Bool(string n, bool v) => new(0x22, n, new[] { (byte)(v ? 1 : 0) });
    static Attr Enum(string n, int v) => new(0x23, n, Be(v));
    static Attr Resolution(string n, int xDpi, int yDpi) => new(0x32, n, Be(xDpi).Concat(Be(yDpi)).Concat(new[] { (byte)3 }).ToArray());
    static Attr RangeOfInt(string n, int min, int max) => new(0x33, n, Be(min).Concat(Be(max)).ToArray());

    static IEnumerable<Attr> Enums(string n, int[] vs)
    {
        foreach (var v in vs) yield return Enum(n, v);
    }

    static byte[] Be(int v) => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };

    static readonly long StartUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    public static async Task Run(Dictionary<string, string> a)
    {
        var port = int.Parse(Program.A(a, "port", "631"), CultureInfo.InvariantCulture);
        var outDir = Program.P(Program.A(a, "out", @"spike\out\ipp"));
        Directory.CreateDirectory(outDir);
        var hl = new HttpListener();
        hl.Prefixes.Add($"http://localhost:{port}/");
        hl.Start();
        Program.Log($"IPP listening http://localhost:{port}/printers/PDFDirect -> {outDir} " +
                    "(需管理員或 netsh http add urlacl)");
        int jobId = 0;
        int lastJobId = 0;
        while (true)
        {
            var ctx = await hl.GetContextAsync();
            _ = Task.Run(() =>
            {
                try { Handle(ctx, port, outDir, ref jobId, ref lastJobId); }
                catch (Exception ex)
                {
                    Program.Log("IPP-ERR " + ex.Message);
                    try { ctx.Response.Abort(); } catch { }
                }
            });
        }
    }

    static void Handle(HttpListenerContext ctx, int port, string outDir, ref int jobId, ref int lastJobId)
    {
        using var ms = new MemoryStream();
        ctx.Request.InputStream.CopyTo(ms);
        var body = ms.ToArray();
        if (body.Length < 8)
        {
            ctx.Response.StatusCode = 400;
            ctx.Response.Close();
            return;
        }

        using var br = new BinaryReader(new MemoryStream(body));
        byte verMaj = br.ReadByte();
        byte verMin = br.ReadByte();
        ushort op = U16(br);
        int reqId = I32(br);
        var attrs = ReadAttrs(br);
        long docStart = br.BaseStream.Position;

        Program.Log($"IPP v{verMaj}.{verMin} op=0x{op:X4} reqId={reqId} path={ctx.Request.RawUrl} attrs={attrs.Count}");
        foreach (var (grp, n, v) in attrs)
            Program.Log($"    [g=0x{grp:X2}] {n} = {v}");

        switch (op)
        {
            case 0x000B: // Get-Printer-Attributes
            {
                var reqUri = attrs.FirstOrDefault(x => x.Name == "printer-uri").Value;
                Respond(ctx, verMaj, verMin, reqId, 0x0000, OpAttrs(), 0x04, PrinterAttrs(port, reqUri));
                break;
            }

            case 0x0002: // Print-Job
            {
                int id = Interlocked.Increment(ref jobId);
                Volatile.Write(ref lastJobId, id);
                var doc = body.AsSpan((int)docStart).ToArray();
                var path = Path.Combine(outDir, $"ippjob-{id}_{DateTime.Now:HHmmss}.bin");
                File.WriteAllBytes(path, doc);
                var magic = DetectMagic(doc);
                var dfmt = attrs.FirstOrDefault(x => x.Name == "document-format").Value ?? "(absent)";
                Program.Log($"PRINT-JOB id={id} bytes={doc.Length} magic={magic} " +
                            $"document-format={dfmt} file={Path.GetFileName(path)}");
                Respond(ctx, verMaj, verMin, reqId, 0x0000, OpAttrs(), 0x02, JobAttrs(port, id, 3));
                break;
            }

            case 0x0005: // Create-Job
            {
                int id = Interlocked.Increment(ref jobId);
                Volatile.Write(ref lastJobId, id);
                Program.Log($"CREATE-JOB id={id}");
                Respond(ctx, verMaj, verMin, reqId, 0x0000, OpAttrs(), 0x02, JobAttrs(port, id, 3));
                break;
            }

            case 0x0006: // Send-Document
            {
                int id = TryGetIntAttr(attrs, "job-id") ?? Volatile.Read(ref lastJobId);
                if (id <= 0) id = Interlocked.Increment(ref jobId);
                var doc = body.AsSpan((int)docStart).ToArray();
                var path = Path.Combine(outDir, $"ippjob-{id}-doc_{DateTime.Now:HHmmss}.bin");
                File.WriteAllBytes(path, doc);
                var magic = DetectMagic(doc);
                var dfmt = attrs.FirstOrDefault(x => x.Name == "document-format").Value ?? "(absent)";
                Program.Log($"SEND-DOCUMENT id={id} bytes={doc.Length} magic={magic} " +
                            $"document-format={dfmt} file={Path.GetFileName(path)}");
                Respond(ctx, verMaj, verMin, reqId, 0x0000, OpAttrs(), 0x02, JobAttrs(port, id, 3));
                break;
            }

            case 0x0008: // Cancel-Job
            {
                int id = TryGetIntAttr(attrs, "job-id") ?? Volatile.Read(ref lastJobId);
                Program.Log($"CANCEL-JOB id={id}");
                Respond(ctx, verMaj, verMin, reqId, 0x0000, OpAttrs());
                break;
            }

            case 0x0009: // Get-Job-Attributes
            {
                int id = TryGetIntAttr(attrs, "job-id") ?? Volatile.Read(ref lastJobId);
                if (id <= 0) id = 1;
                Respond(ctx, verMaj, verMin, reqId, 0x0000, OpAttrs(), 0x02, JobAttrs(port, id, 9));
                break;
            }

            case 0x000A: // Get-Jobs
                Respond(ctx, verMaj, verMin, reqId, 0x0000, OpAttrs());
                break;

            case 0x0004: // Validate-Job
                Respond(ctx, verMaj, verMin, reqId, 0x0000, OpAttrs());
                break;

            default:
                Respond(ctx, verMaj, verMin, reqId, 0x0501, OpAttrs()); // server-error-operation-not-supported
                Program.Log($"IPP unsupported op 0x{op:X4} (client may retry or surface error)");
                break;
        }
    }

    static string DetectMagic(byte[] doc)
    {
        if (doc.Length >= 4 && doc[0] == '%' && doc[1] == 'P' && doc[2] == 'D' && doc[3] == 'F') return "%PDF";
        if (doc.Length >= 4 && doc[0] == 'R' && doc[1] == 'a' && doc[2] == 'S' && doc[3] == '2') return "PWG-RaS2";
        if (doc.Length >= 2 && doc[0] == '%' && doc[1] == '!') return "%!PS";
        if (doc.Length >= 2 && doc[0] == '%' && doc[1] == '-') return "%-PJL";
        return "other:" + BitConverter.ToString(doc, 0, Math.Min(8, doc.Length));
    }

    static int? TryGetIntAttr(List<(byte Group, string Name, string Value)> attrs, string name)
    {
        var hit = attrs.FirstOrDefault(x => x.Name == name);
        return hit.Name != null && int.TryParse(hit.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var val)
            ? val
            : null;
    }

    static List<(byte Group, string Name, string Value)> ReadAttrs(BinaryReader br)
    {
        var list = new List<(byte, string, string)>();
        byte currentGroup = 0x00;
        string lastName = "";
        while (br.BaseStream.Position < br.BaseStream.Length)
        {
            byte tag = br.ReadByte();
            if (tag == 0x03) break; // end-of-attributes-tag
            if (tag <= 0x0F)
            {
                currentGroup = tag;
                lastName = "";
                continue;
            }

            ushort nameLen = U16(br);
            string name = nameLen > 0 ? Encoding.UTF8.GetString(br.ReadBytes(nameLen)) : lastName;
            if (nameLen > 0) lastName = name;

            ushort vLen = U16(br);
            var val = br.ReadBytes(vLen);
            string s = tag switch
            {
                0x21 or 0x23 when val.Length == 4 => I32BE(val).ToString(CultureInfo.InvariantCulture),
                0x22 => (val.Length > 0 && val[0] != 0).ToString(),
                >= 0x41 and <= 0x49 => Encoding.UTF8.GetString(val),
                _ => BitConverter.ToString(val)
            };
            list.Add((currentGroup, name, s));
        }
        return list;
    }

    static List<Attr> OpAttrs() => new()
    {
        Charset("attributes-charset", "utf-8"),
        NaturalLanguage("attributes-natural-language", "en-us"),
    };

    static List<Attr> PrinterAttrs(int port, string? reqPrinterUri = null)
    {
        int uptime = Math.Max(1, (int)(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - StartUnix));
        var scheme = !string.IsNullOrEmpty(reqPrinterUri) &&
                     reqPrinterUri.StartsWith("ipp://", StringComparison.OrdinalIgnoreCase)
            ? "ipp"
            : "http";
        var printerUri = $"{scheme}://localhost:{port}/printers/PDFDirect";
        var l = new List<Attr>
        {
            Uri("printer-uri-supported", printerUri),
            Uri("printer-uuid", "urn:uuid:b8a1e3f0-5a4c-4c3e-9a1b-2d4f6e8a0c12"),
            Text("printer-device-id", "MFG:PDFSaver;MDL:PDFDirect;CMD:PDF,PWGRaster;CLS:PRINTER;DES:PDFSaver Spike IPP;"),
            Name("printer-dns-sd-name", "PDFDirect"),
            Text("printer-location", "Local"),
            Uri("printer-more-info", $"http://localhost:{port}/"),
            Name("printer-firmware-name", "PDFSaver"),
            Text("printer-firmware-string-version", "1.0"),
            Text("mopria-certified", "1.3"),
            Keyword("uri-security-supported", "none"),
            Keyword("uri-authentication-supported", "none"),
            Name("printer-name", "PDFDirect"),
            Text("printer-info", "PDFSaver Spike IPP"),
            Text("printer-make-and-model", "PDFSaver Spike 1.0"),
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
            Int("queued-job-count", 0),
            Keyword("pdl-override-supported", "attempted"),
            Bool("color-supported", true),
            Keyword("compression-supported", "none"),
            Int("printer-up-time", uptime),
            Bool("multiple-document-jobs-supported", false),
            Keyword("media-type-supported", "stationery"),
            Keyword("media-supported", "iso_a4_210x297mm"),
            Keyword("media-supported", "na_letter_8.5x11in"),
            Keyword("media-supported", "na_legal_8.5x14in"),
            Keyword("media-supported", "iso_a5_148x210mm"),
            Keyword("media-default", "iso_a4_210x297mm"),
            Keyword("media-ready", "iso_a4_210x297mm"),
            Int("media-top-margin-supported", 0),
            Int("media-bottom-margin-supported", 0),
            Int("media-left-margin-supported", 0),
            Int("media-right-margin-supported", 0),
            Keyword("print-color-mode-default", "color"),
            Keyword("print-color-mode-supported", "color"),
            Keyword("print-color-mode-supported", "monochrome"),
            Keyword("sides-default", "one-sided"),
            Keyword("sides-supported", "one-sided"),
            Int("copies-default", 1),
            RangeOfInt("copies-supported", 1, 99),
            Enum("orientation-requested-default", 3),
            Enum("orientation-requested-supported", 3),
            Enum("orientation-requested-supported", 4),
            Resolution("printer-resolution-default", 300, 300),
            Resolution("printer-resolution-supported", 300, 300),
            Resolution("printer-resolution-supported", 600, 600),
            Enum("print-quality-default", 4),
            Enum("print-quality-supported", 3),
            Enum("print-quality-supported", 4),
            Enum("print-quality-supported", 5),
            Resolution("pwg-raster-document-resolution-supported", 300, 300),
            Keyword("pwg-raster-document-type-supported", "srgb_8"),
            Keyword("pwg-raster-document-type-supported", "sgray_8"),
            Keyword("pwg-raster-document-sheet-back", "normal"),
        };
        l.AddRange(Enums("operations-supported", new[] { 2, 4, 5, 6, 8, 9, 10, 11 }));
        return l;
    }

    static List<Attr> JobAttrs(int port, int id, int state) => new()
    {
        Uri("job-uri", $"http://localhost:{port}/jobs/{id}"),
        Int("job-id", id),
        Uri("job-printer-uri", $"http://localhost:{port}/printers/PDFDirect"),
        Name("job-name", $"job-{id}"),
        Enum("job-state", state),
        Keyword("job-state-reasons", state == 9 ? "job-completed-successfully" : "none"),
    };

    static void Respond(
        HttpListenerContext ctx, byte verMaj, byte verMin, int reqId, ushort status,
        List<Attr> opAttrs, byte extraGroupTag = 0, List<Attr>? extraAttrs = null)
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

        void WriteGroup(byte groupTag, List<Attr> attrs)
        {
            o.WriteByte(groupTag);
            string lastName = "";
            foreach (var at in attrs)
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
        W16(status);
        W32(reqId);
        WriteGroup(0x01, opAttrs);
        if (extraGroupTag != 0 && extraAttrs != null && extraAttrs.Count > 0)
            WriteGroup(extraGroupTag, extraAttrs);
        o.WriteByte(0x03); // end-of-attributes-tag

        var resp = o.ToArray();
        ctx.Response.ContentType = "application/ipp";
        ctx.Response.ContentLength64 = resp.Length;
        ctx.Response.OutputStream.Write(resp);
        ctx.Response.Close();
        int totalAttrs = opAttrs.Count + (extraAttrs?.Count ?? 0);
        Program.Log($"IPP responded op-status=0x{status:X4} attrs={totalAttrs} bytes={resp.Length}");
    }

    static ushort U16(BinaryReader r) => (ushort)((r.ReadByte() << 8) | r.ReadByte());
    static int I32(BinaryReader r) => I32BE(r.ReadBytes(4));
    static int I32BE(byte[] b) => (b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3];
}
