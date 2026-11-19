using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace SpikeRunner;

public static class Listen
{
    public static async Task Run(Dictionary<string, string> a)
    {
        var port = int.Parse(Program.A(a, "port", "9100"), CultureInfo.InvariantCulture);
        var outDir = Program.P(Program.A(a, "out", @"%TEMP%\spike-a"));
        Directory.CreateDirectory(outDir);
        var log = Path.Combine(outDir, "session.log");

        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        Program.Log($"LISTENING 127.0.0.1:{port} -> {outDir} (Ctrl-C to stop)");

        int seq = 0;
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync();
            var sw = Stopwatch.StartNew();
            var path = Path.Combine(outDir, $"job-{++seq:D3}_{DateTime.Now:HHmmss}.ps");
            long total = 0;
            var head = new byte[8];
            int headFilled = 0;
            var tail = new byte[64];
            int tailFilled = 0;
            try
            {
                using var stream = client.GetStream();
                await using var fs = File.Create(path);
                var buf = new byte[65536];
                while (true)
                {
                    int n = await stream.ReadAsync(buf);
                    if (n <= 0) break;
                    if (headFilled < head.Length)
                    {
                        int take = Math.Min(head.Length - headFilled, n);
                        Array.Copy(buf, 0, head, headFilled, take);
                        headFilled += take;
                    }
                    if (n >= tail.Length)
                    {
                        Array.Copy(buf, n - tail.Length, tail, 0, tail.Length);
                        tailFilled = tail.Length;
                    }
                    else
                    {
                        Array.Copy(tail, n, tail, 0, tail.Length - n);
                        Array.Copy(buf, 0, tail, tail.Length - n, n);
                        tailFilled = Math.Min(tailFilled + n, tail.Length);
                    }
                    await fs.WriteAsync(buf.AsMemory(0, n));
                    total += n;
                }
            }
            catch (IOException) { /* client reset: still log */ }

            var magic = Magic(head, headFilled);
            var eofTail = FindTailMarker(tail, tail.Length - tailFilled, tailFilled);
            var line = $"CLOSED seq={seq:D3} bytes={total} magic={magic} tail={eofTail} " +
                       $"dur={sw.ElapsedMilliseconds}ms file={Path.GetFileName(path)}";
            Program.Log(line);
            File.AppendAllText(log, line + Environment.NewLine);
        }
    }

    static string Magic(byte[] h, int len)
    {
        if (len >= 4 && h[0] == '%' && h[1] == 'P' && h[2] == 'D' && h[3] == 'F') return "%PDF";
        if (len >= 2 && h[0] == '%' && h[1] == '!') return "%!PS";
        if (len >= 2 && h[0] == '%' && h[1] == '-') return "%-PJL";
        if (len >= 1 && h[0] == 0x04) return "Ctrl-D";
        return "unknown:" + BitConverter.ToString(h, 0, len);
    }

    static string FindTailMarker(byte[] t, int offset, int len)
    {
        var s = Encoding.Latin1.GetString(t, offset, len);
        bool hasEof = s.Contains("%%EOF", StringComparison.Ordinal);
        bool hasCtrlD = s.Contains('\x04');
        if (hasEof && hasCtrlD) return "has-%%EOF+CtrlD";
        if (hasEof) return "has-%%EOF";
        if (hasCtrlD) return "has-CtrlD";
        return "no-eof-marker";
    }
}
