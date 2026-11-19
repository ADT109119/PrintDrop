using System.Globalization;

namespace SpikeRunner;

public static class Program
{
    public static async Task<int> Main(string[] argv)
    {
        if (argv.Length == 0) { Help(); return 1; }
        var cmd = argv[0];
        var a = ParseArgs(argv.Skip(1).ToArray());
        try
        {
            switch (cmd)
            {
                case "setup": PrinterAdmin.Setup(a); break;
                case "teardown": PrinterAdmin.Teardown(a); break;
                case "deleteport": PrinterAdmin.DeletePort(a); break;
                case "listen": await Listen.Run(a); break;
                case "send": Send.Run(a); break;
                case "jobs": PrinterAdmin.PrintJobs(a); break;
                case "status": PrinterAdmin.PrintStatus(a); break;
                case "restart": PrinterAdmin.JobControl(a, PrinterAdmin.JOB_CONTROL_RESTART); break;
                case "cancel": PrinterAdmin.JobControl(a, PrinterAdmin.JOB_CONTROL_CANCEL); break;
                case "matrix": GsMatrix.Run(a); break;
                case "inspect": Inspect.Run(a); break;
                case "heads": Inspect.Heads(a); break;
                case "ipplist": await IppServer.Run(a); break;
                default: Help(); return 1;
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FATAL: " + ex);
            return 2;
        }
    }

    public static Dictionary<string, string> ParseArgs(string[] argv)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < argv.Length; i++)
        {
            if (!argv[i].StartsWith("--")) continue;
            var key = argv[i][2..];
            if (i + 1 < argv.Length && !argv[i + 1].StartsWith("--"))
            {
                d[key] = argv[i + 1];
                i++;
            }
            else
            {
                d[key] = "true";
            }
        }
        return d;
    }

    public static string A(Dictionary<string, string> d, string key, string def)
        => d.TryGetValue(key, out var v) ? v : def;

    public static string P(string s) => Environment.ExpandEnvironmentVariables(s);

    public static void Log(string msg)
        => Console.WriteLine($"{DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)} {msg}");

    static void Help() => Console.WriteLine(
        "SpikeRunner <cmd> [--key value ...]\n" +
        " setup --printer <p> --port-name <n> [--host 127.0.0.1] [--port 9100] [--driver \"MS Publisher Color Printer\"] [--snmp true|false] [--bidi true|false]\n" +
        " teardown --printer <p> --port-name <n> | deleteport --port-name <n>\n" +
        " listen --port 9100 --out %TEMP%\\spike-a\n" +
        " send --printer <p> [--pages 1] [--content text|image|cjk] [--landscape]\n" +
        " jobs|status --printer <p> | restart|cancel --printer <p> --job <id>\n" +
        " matrix [--gs <exe>] --fixtures <dir> --out <dir> [--timeout 120]\n" +
        " inspect --file <pdf-or-ps> | heads --dir <psdir> | ipplist --port 631 --out <dir>");
}
