using System.Diagnostics;
using System.Globalization;

namespace SpikeRunner;

public static class GsMatrix
{
    record Combo(string Name, string[] Stage1, string[]? Stage2 = null);

    static readonly Combo[] Combos =
    {
        new("raw", Array.Empty<string>()),
        new("fitA4", new[]{"-dFIXEDMEDIA","-dPSFitPage","-dDEVICEWIDTHPOINTS=595.28","-dDEVICEHEIGHTPOINTS=841.89"}),
        new("fitA4autorot", new[]{"-dFIXEDMEDIA","-dPSFitPage","-dDEVICEWIDTHPOINTS=595.28","-dDEVICEHEIGHTPOINTS=841.89","-dAutoRotatePages=/PageByPage"}),
        new("fitLetter", new[]{"-dFIXEDMEDIA","-dPSFitPage","-dDEVICEWIDTHPOINTS=612","-dDEVICEHEIGHTPOINTS=792"}),
        new("2stageA4", Array.Empty<string>(),
            new[]{"-dFIXEDMEDIA","-dPDFFitPage","-dDEVICEWIDTHPOINTS=595.28","-dDEVICEHEIGHTPOINTS=841.89"}),
        new("gray", new[]{"-dColorConversionStrategy=/Gray","-dProcessColorModel=/DeviceGray"}),
        new("noembed", new[]{"-dEmbedAllFonts=false"}),
        new("jpeg300", new[]{"-dColorImageFilter=/DCTEncode","-dColorImageResolution=300"}),
    };

    public static void Run(Dictionary<string, string> a)
    {
        var gs = ResolveGsPath(a);
        var fixtures = Program.P(Program.A(a, "fixtures", @"spike\fixtures"));
        var outDir = Program.P(Program.A(a, "out", @"spike\out\matrix"));
        var timeoutMs = int.Parse(Program.A(a, "timeout", "120"), CultureInfo.InvariantCulture) * 1000;
        Directory.CreateDirectory(outDir);
        var csv = Path.Combine(outDir, "matrix.csv");
        File.WriteAllText(csv, "fixture,combo,exit,bytes,seconds\n");

        Program.Log($"MATRIX using gs={gs}");
        foreach (var f in Directory.GetFiles(fixtures, "*.ps", SearchOption.AllDirectories))
        {
            string tag = Path.GetFileNameWithoutExtension(f);
            foreach (var c in Combos)
            {
                string finalPath = Path.Combine(outDir, $"{tag}.{c.Name}.pdf");
                int exit;
                double sec;
                string err;
                if (c.Stage2 == null)
                {
                    (exit, _, sec, err) = RunGs(gs, c.Stage1, f, finalPath, timeoutMs);
                }
                else
                {
                    var mid = Path.Combine(outDir, $"{tag}.{c.Name}.stage1.pdf");
                    double sec1, sec2 = 0;
                    (exit, _, sec1, err) = RunGs(gs, c.Stage1, f, mid, timeoutMs);
                    if (exit == 0)
                        (exit, _, sec2, err) = RunGs(gs, c.Stage2, mid, finalPath, timeoutMs);
                    sec = sec1 + sec2;
                }

                var bytes = File.Exists(finalPath) ? new FileInfo(finalPath).Length : 0;
                var line = $"{tag},{c.Name},{exit},{bytes},{sec.ToString("F1", CultureInfo.InvariantCulture)}";
                Program.Log("MATRIX " + line);
                if (exit != 0 && !string.IsNullOrWhiteSpace(err))
                    Program.Log($"GS-OUTPUT ({tag}/{c.Name}): {err.Trim()}");
                File.AppendAllText(csv, line + Environment.NewLine);
            }
        }
        Program.Log($"DONE csv={csv}");
    }

    static string ResolveGsPath(Dictionary<string, string> a)
    {
        if (a.TryGetValue("gs", out var gsRaw) && !string.IsNullOrWhiteSpace(gsRaw))
        {
            var gsExplicit = Program.P(gsRaw);
            if (File.Exists(gsExplicit)) return gsExplicit;
            throw new FileNotFoundException($"Specified Ghostscript executable not found: {gsExplicit}");
        }

        var vendorRoot = Program.P(@"tools\vendor\gs");
        if (Directory.Exists(vendorRoot))
        {
            var match = Directory.GetFiles(vendorRoot, "gswin64c.exe", SearchOption.AllDirectories)
                .OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (match != null) return match;
        }

        throw new FileNotFoundException($"gswin64c.exe not found under '{vendorRoot}'. Pass --gs <path> explicitly.");
    }

    static (int ExitCode, long Bytes, double Seconds, string Stderr) RunGs(
        string gs, string[] extra, string input, string output, int timeoutMs)
    {
        if (File.Exists(output)) File.Delete(output);
        var psi = new ProcessStartInfo(gs)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false
        };
        foreach (var x in new[] { "-dSAFER", "-dBATCH", "-dNOPAUSE", "-dQUIET", "-sDEVICE=pdfwrite" })
            psi.ArgumentList.Add(x);
        foreach (var x in extra) psi.ArgumentList.Add(x);
        psi.ArgumentList.Add($"-sOutputFile={output}");
        psi.ArgumentList.Add(input);

        var sw = Stopwatch.StartNew();
        using var p = Process.Start(psi)!;
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();

        if (!p.WaitForExit(timeoutMs))
        {
            try { p.Kill(true); } catch { }
            return (-1, 0, sw.Elapsed.TotalSeconds, "TIMEOUT-KILLED");
        }

        Task.WhenAll(outTask, errTask).Wait(2000);
        var stdOut = outTask.IsCompletedSuccessfully ? outTask.Result.Trim() : "";
        var stdErr = errTask.IsCompletedSuccessfully ? errTask.Result.Trim() : "";
        var diag = (stdOut.Length > 0, stdErr.Length > 0) switch
        {
            (true, true) => stdOut + Environment.NewLine + stdErr,
            (true, false) => stdOut,
            (false, true) => stdErr,
            _ => ""
        };
        var bytes = File.Exists(output) ? new FileInfo(output).Length : 0;
        return (p.ExitCode, bytes, sw.Elapsed.TotalSeconds, diag);
    }
}
