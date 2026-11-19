using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;

namespace SpikeRunner;

public static class PrinterAdmin
{
    public const int JOB_CONTROL_CANCEL = 3;
    public const int JOB_CONTROL_RESTART = 4;

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool OpenPrinter(string pPrinterName, out IntPtr phPrinter, IntPtr pDefault);

    [DllImport("winspool.drv", SetLastError = true)]
    static extern bool SetJob(IntPtr hPrinter, int JobId, int Level, IntPtr pJob, int Command);

    [DllImport("winspool.drv", SetLastError = true)]
    static extern bool ClosePrinter(IntPtr hPrinter);

    static ManagementScope Cim()
    {
        var s = new ManagementScope(@"\\localhost\root\cimv2");
        s.Options.EnablePrivileges = true;
        s.Connect();
        return s;
    }

    static string EscapeWmiLiteral(string value)
        => value.Replace("\\", "\\\\").Replace("\"", "\\\"");

    static string EscapeWqlLikePrefix(string value)
        => value.Replace("'", "''");

    public static void Setup(Dictionary<string, string> a)
    {
        var portName = Program.A(a, "port-name", "PDFSaver-SPK");
        var printer = Program.A(a, "printer", "PDF-Saver-Spike");
        var host = Program.A(a, "host", "127.0.0.1");
        var portNumber = int.Parse(Program.A(a, "port", "9100"), CultureInfo.InvariantCulture);
        var driver = Program.A(a, "driver", "MS Publisher Color Printer");
        var snmp = bool.Parse(Program.A(a, "snmp", "false"));
        bool? bidi = a.TryGetValue("bidi", out var bidiRaw) ? bool.Parse(bidiRaw) : null;

        CreateTcpPort(portName, host, portNumber, snmp);
        Program.Log($"PORT created {portName} -> {host}:{portNumber} raw snmp={snmp}");
        CreatePrinter(printer, driver, portName, bidi);
        Program.Log($"PRINTER created {printer} (driver={driver}, port={portName}, bidi={(bidi.HasValue ? bidi.Value.ToString() : "default")})");
    }

    static void CreateTcpPort(string name, string host, int portNumber, bool snmp)
    {
        var scope = Cim();
        using var cls = new ManagementClass(scope, new ManagementPath("Win32_TCPIPPrinterPort"), null);
        using var inst = cls.CreateInstance();
        inst["Name"] = name;
        inst["HostAddress"] = host;
        inst["PortNumber"] = (uint)portNumber;
        inst["Protocol"] = 1u; // 1=RAW, 2=LPR
        inst["SNMPEnabled"] = snmp;
        inst.Put(new PutOptions { Type = PutType.UpdateOrCreate });
    }

    static void CreatePrinter(string name, string driver, string port, bool? bidi)
    {
        var scope = Cim();
        using var cls = new ManagementClass(scope, new ManagementPath("Win32_Printer"), null);
        using var inst = cls.CreateInstance();
        inst["DeviceID"] = name;
        inst["Name"] = name;
        inst["DriverName"] = driver;
        inst["PortName"] = port;
        inst["Network"] = false;
        inst["Shared"] = false;
        if (bidi.HasValue)
            inst["EnableBIDI"] = bidi.Value;
        inst.Put(new PutOptions { Type = PutType.UpdateOrCreate });
    }

    public static void Teardown(Dictionary<string, string> a)
    {
        DeletePrinterOnly(a);
        DeletePort(a);
    }

    static bool TryGetObject(ManagementScope scope, string relativePath, out ManagementObject? mo)
    {
        mo = new ManagementObject(scope, new ManagementPath(relativePath), null);
        try
        {
            mo.Get();
            return true;
        }
        catch (ManagementException)
        {
            mo.Dispose();
            mo = null;
            return false;
        }
    }

    public static void DeletePrinterOnly(Dictionary<string, string> a)
    {
        var printer = Program.A(a, "printer", "PDF-Saver-Spike");
        var scope = Cim();
        var path = $"Win32_Printer.DeviceID=\"{EscapeWmiLiteral(printer)}\"";
        if (!TryGetObject(scope, path, out var mo) || mo == null)
        {
            Program.Log($"PRINTER not found, skip delete: {printer}");
            return;
        }
        using (mo)
        {
            mo.Delete();
        }
        Program.Log($"PRINTER deleted {printer}");
    }

    public static void DeletePort(Dictionary<string, string> a)
    {
        var portName = Program.A(a, "port-name", "PDFSaver-SPK");
        var scope = Cim();
        var path = $"Win32_TCPIPPrinterPort.Name=\"{EscapeWmiLiteral(portName)}\"";
        if (!TryGetObject(scope, path, out var mo) || mo == null)
        {
            Program.Log($"PORT not found, skip delete: {portName}");
            return;
        }
        using (mo)
        {
            mo.Delete();
        }
        Program.Log($"PORT deleted {portName}");
    }

    public static void PrintJobs(Dictionary<string, string> a)
    {
        var printer = Program.A(a, "printer", "PDF-Saver-Spike");
        using var en = new ManagementObjectSearcher(
            Cim(),
            new ObjectQuery($"SELECT * FROM Win32_PrintJob WHERE Name LIKE '{EscapeWqlLikePrefix(printer)},%'"));
        int n = 0;
        foreach (ManagementObject j in en.Get())
        {
            using (j)
            {
                n++;
                var submitted = j["TimeSubmitted"] is string ts && ts.Length > 0
                    ? ManagementDateTimeConverter.ToDateTime(ts).ToString("HH:mm:ss", CultureInfo.InvariantCulture)
                    : "?";
                Program.Log($"JOB id={j["JobId"]} status={j["JobStatus"]} size={j["Size"]} " +
                            $"pages={j["TotalPages"]}/{j["PagesPrinted"]} submitted={submitted} " +
                            $"doc={j["Document"]} name={j["Name"]}");
            }
        }
        if (n == 0) Program.Log("JOBS none (queue empty)");
    }

    public static void PrintStatus(Dictionary<string, string> a)
    {
        var printer = Program.A(a, "printer", "PDF-Saver-Spike");
        var scope = Cim();
        using var mo = new ManagementObject(scope, new ManagementPath($"Win32_Printer.DeviceID=\"{EscapeWmiLiteral(printer)}\""), null);
        mo.Get();
        Program.Log($"STATUS workOffline={mo["WorkOffline"]} extended={mo["ExtendedPrinterStatus"]} " +
                    $"printerStatus={mo["PrinterStatus"]} detectedError={mo["DetectedErrorState"]} " +
                    $"default={mo["Default"] is bool def && def}");
        try
        {
            Program.Log($"STATUS enableBidi property probe -> {mo.GetPropertyValue("EnableBIDI") ?? "(null/not-present)"}");
        }
        catch (Exception ex)
        {
            Program.Log($"STATUS enableBidi NOT AVAILABLE via WMI: {ex.GetType().Name}");
        }
    }

    public static void JobControl(Dictionary<string, string> a, int command)
    {
        var printer = Program.A(a, "printer", "PDF-Saver-Spike");
        var jobId = int.Parse(Program.A(a, "job", "0"), CultureInfo.InvariantCulture);
        if (!OpenPrinter(printer, out var h, IntPtr.Zero))
            throw new InvalidOperationException($"OpenPrinter failed err={Marshal.GetLastWin32Error()}");
        try
        {
            var ok = SetJob(h, jobId, 0, IntPtr.Zero, command);
            Program.Log($"JOBCONTROL cmd={command} job={jobId} ok={ok} err={(ok ? 0 : Marshal.GetLastWin32Error())}");
        }
        finally
        {
            ClosePrinter(h);
        }
    }
}
