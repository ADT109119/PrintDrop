using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SpikeRunner;

public static class Inspect
{
    public static void Run(Dictionary<string, string> a)
    {
        var file = Program.P(Program.A(a, "file", ""));
        var bytes = File.ReadAllBytes(file);
        var s = Encoding.Latin1.GetString(bytes);
        if (s.StartsWith("%PDF", StringComparison.Ordinal))
        {
            var mboxes = Regex.Matches(s, @"/MediaBox\s*\[([^\]]+)\]");
            var countsByBox = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (Match m in mboxes)
            {
                var v = m.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
                if (v.Length < 4) continue;
                var wPt = v[2] - v[0];
                var hPt = v[3] - v[1];
                var label = $"{wPt:F1}x{hPt:F1}pt = {wPt * 25.4 / 72:F1}x{hPt * 25.4 / 72:F1}mm";
                countsByBox[label] = countsByBox.TryGetValue(label, out var c) ? c + 1 : 1;
            }
            foreach (var kv in countsByBox)
                Program.Log($"MEDIABOX {kv.Key} (x{kv.Value})");

            var countMatches = Regex.Matches(s, @"/Count\s+(\d+)");
            var pageCount = countMatches.Count > 0
                ? countMatches.Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).Max().ToString(CultureInfo.InvariantCulture)
                : "(none)";
            Program.Log($"COUNT {pageCount}");
            Program.Log($"TYPE3={HasToken(s, "/Subtype", "/Type3")} " +
                        $"TYPE0={HasToken(s, "/Subtype", "/Type0")} " +
                        $"TTF={HasToken(s, "/Subtype", "/TrueType")} " +
                        $"TYPE1={HasToken(s, "/Subtype", "/Type1")}");

            if (countsByBox.Count == 0)
                Program.Log("WARN no uncompressed /MediaBox found - verify visually");
        }
        else
        {
            Program.Log("NOT-PDF first8=" + BitConverter.ToString(bytes, 0, Math.Min(8, bytes.Length)));
        }
    }

    static bool HasToken(string s, string key, string val)
        => s.Contains(key + " " + val, StringComparison.Ordinal) ||
           s.Contains(key + val, StringComparison.Ordinal);

    public static void Heads(Dictionary<string, string> a)
    {
        var dir = Program.P(Program.A(a, "dir", @"spike\fixtures"));
        foreach (var f in Directory.GetFiles(dir, "*.ps", SearchOption.AllDirectories))
        {
            var len = new FileInfo(f).Length;
            Program.Log($"--- {Path.GetFileName(f)} ({len} B)");
            var head = new byte[Math.Min(4096, len)];
            using (var fs = File.OpenRead(f)) fs.ReadExactly(head);
            var lines = Encoding.Latin1.GetString(head).Split('\n');
            if (lines.Length > 0)
                Program.Log("    [FIRST] " + EscapeControlChars(lines[0].TrimEnd('\r')));
            foreach (var line in lines.Where(l => l.TrimStart().StartsWith("%%", StringComparison.Ordinal)))
                Program.Log("    " + EscapeControlChars(line.TrimEnd('\r')));
        }
    }

    static string EscapeControlChars(string input)
    {
        var sb = new StringBuilder(input.Length);
        foreach (char c in input)
        {
            if (c < 0x20 || c == 0x7F)
                sb.Append($"\\x{(int)c:X2}");
            else
                sb.Append(c);
        }
        return sb.ToString();
    }
}
