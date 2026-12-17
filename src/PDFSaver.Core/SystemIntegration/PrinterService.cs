using System.Drawing;
using System.Drawing.Printing;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;

namespace PDFSaver.Core.SystemIntegration;

public sealed record PrinterInfo(
    bool Exists,
    string Name,
    string? DriverName,
    string? PortName,
    int PrinterStatus,
    bool WorkOffline);

public sealed record QueuedPrintJob(
    int JobId,
    string Status,
    string Document,
    long Size,
    int TotalPages,
    DateTime? TimeSubmitted);

/// <summary>
/// Manages Windows IPP Class Driver printer installation (WMI MSFT_Printer) and normal-privilege queue inspection/control (WMI + winspool).
/// </summary>
public sealed class PrinterService
{
    public const int JOB_CONTROL_RESTART = 4;
    public const int JOB_CONTROL_DELETE = 5;

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool OpenPrinter(string pPrinterName, out IntPtr phPrinter, IntPtr pDefault);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool SetJob(IntPtr hPrinter, int JobId, int Level, IntPtr pJob, int Command);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool ClosePrinter(IntPtr hPrinter);

    private static ManagementScope ConnectScope(string ns)
    {
        var scope = new ManagementScope(ns);
        scope.Options.EnablePrivileges = true;
        scope.Connect();
        return scope;
    }

    private static string EscapeWmiLiteral(string value)
        => value.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static string EscapeWqlLikePrefix(string value)
        => value.Replace("'", "''");

    /// <summary>
    /// Installs a virtual IPP printer bound to the given loopback IPP URL using Microsoft IPP Class Driver (requires elevation).
    /// Note: The local IPP listener must already be running when calling this method.
    /// </summary>
    public void InstallIppPrinter(string printerName, string ippUrl)
    {
        var scope = ConnectScope(@"\\localhost\root\StandardCimv2");
        using var cls = new ManagementClass(scope, new ManagementPath("MSFT_Printer"), null);
        using var inParams = cls.GetMethodParameters("AddByAdaptivePort")
            ?? throw new InvalidOperationException("無法取得 WMI MSFT_Printer.AddByAdaptivePort 方法參數（目前系統可能不支援 IPP Adaptive Port）。");
        inParams["Name"] = printerName;
        inParams["IppUrl"] = ippUrl;

        using var outParams = cls.InvokeMethod("AddByAdaptivePort", inParams, null);
        ValidateWmiReturnValue(TryGetPropertyValue(outParams, "ReturnValue"), "MSFT_Printer.AddByAdaptivePort");
    }

    internal static object? TryGetPropertyValue(ManagementBaseObject? obj, string propertyName)
    {
        if (obj == null)
            return null;

        foreach (PropertyData prop in obj.Properties)
        {
            if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase))
                return prop.Value;
        }
        return null;
    }

    internal static void ValidateWmiReturnValue(object? rawReturnValue, string methodName)
    {
        if (rawReturnValue == null)
            return;

        var rv = Convert.ToInt32(rawReturnValue, CultureInfo.InvariantCulture);
        if (rv != 0)
            throw new InvalidOperationException($"{methodName} failed with ReturnValue={rv}.");
    }

    public bool RemovePrinter(string printerName)
    {
        var scope = ConnectScope(@"\\localhost\root\cimv2");
        var path = $"Win32_Printer.DeviceID=\"{EscapeWmiLiteral(printerName)}\"";
        using var mo = new ManagementObject(scope, new ManagementPath(path), null);
        try
        {
            mo.Get();
            mo.Delete();
            return true;
        }
        catch (ManagementException)
        {
            return false;
        }
    }

    public PrinterInfo GetPrinterInfo(string printerName)
    {
        var scope = ConnectScope(@"\\localhost\root\cimv2");
        var path = $"Win32_Printer.DeviceID=\"{EscapeWmiLiteral(printerName)}\"";
        using var mo = new ManagementObject(scope, new ManagementPath(path), null);
        try
        {
            mo.Get();
            return new PrinterInfo(
                Exists: true,
                Name: mo["Name"]?.ToString() ?? printerName,
                DriverName: mo["DriverName"]?.ToString(),
                PortName: mo["PortName"]?.ToString(),
                PrinterStatus: mo["PrinterStatus"] != null ? Convert.ToInt32(mo["PrinterStatus"], CultureInfo.InvariantCulture) : 0,
                WorkOffline: mo["WorkOffline"] is bool wo && wo);
        }
        catch (ManagementException)
        {
            return new PrinterInfo(false, printerName, null, null, 0, false);
        }
    }

    public Dictionary<string, PrinterInfo> GetAllInstalledPrinters()
    {
        var result = new Dictionary<string, PrinterInfo>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var scope = ConnectScope(@"\\localhost\root\cimv2");
            using var searcher = new ManagementObjectSearcher(
                scope,
                new ObjectQuery("SELECT Name, DriverName, PortName, PrinterStatus, WorkOffline FROM Win32_Printer"));
            foreach (ManagementObject mo in searcher.Get())
            {
                using (mo)
                {
                    var name = mo["Name"]?.ToString();
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    result[name] = new PrinterInfo(
                        Exists: true,
                        Name: name,
                        DriverName: mo["DriverName"]?.ToString(),
                        PortName: mo["PortName"]?.ToString(),
                        PrinterStatus: mo["PrinterStatus"] != null ? Convert.ToInt32(mo["PrinterStatus"], CultureInfo.InvariantCulture) : 0,
                        WorkOffline: mo["WorkOffline"] is bool wo && wo);
                }
            }
        }
        catch (ManagementException)
        {
            // Return whatever was collected
        }
        return result;
    }

    public List<QueuedPrintJob> GetQueuedJobs(string printerName)
    {
        var scope = ConnectScope(@"\\localhost\root\cimv2");
        using var searcher = new ManagementObjectSearcher(
            scope,
            new ObjectQuery($"SELECT * FROM Win32_PrintJob WHERE Name LIKE '{EscapeWqlLikePrefix(printerName)},%'"));

        var jobs = new List<QueuedPrintJob>();
        foreach (ManagementObject j in searcher.Get())
        {
            using (j)
            {
                DateTime? submitted = j["TimeSubmitted"] is string ts && ts.Length > 0
                    ? ManagementDateTimeConverter.ToDateTime(ts)
                    : null;

                jobs.Add(new QueuedPrintJob(
                    JobId: j["JobId"] != null ? Convert.ToInt32(j["JobId"], CultureInfo.InvariantCulture) : 0,
                    Status: j["JobStatus"]?.ToString() ?? "",
                    Document: j["Document"]?.ToString() ?? "",
                    Size: j["Size"] != null ? Convert.ToInt64(j["Size"], CultureInfo.InvariantCulture) : 0,
                    TotalPages: j["TotalPages"] != null ? Convert.ToInt32(j["TotalPages"], CultureInfo.InvariantCulture) : 0,
                    TimeSubmitted: submitted));
            }
        }
        return jobs;
    }

    public (bool Success, int Win32Error) RestartJob(string printerName, int jobId)
        => SendJobControl(printerName, jobId, JOB_CONTROL_RESTART);

    public (bool Success, int Win32Error) DeleteJob(string printerName, int jobId)
        => SendJobControl(printerName, jobId, JOB_CONTROL_DELETE);

    public void SendSelfTestPage(string printerName, string documentName = "PrintDrop Install Self-Test")
    {
        using var doc = new PrintDocument();
        doc.PrinterSettings.PrinterName = printerName;
        doc.DocumentName = documentName;
        doc.PrintPage += (_, e) =>
        {
            var g = e.Graphics!;
            using var titleFont = new Font("Microsoft JhengHei", 16, FontStyle.Bold);
            using var bodyFont = new Font("Microsoft JhengHei", 11);
            g.DrawString("PrintDrop Self-Test Page", titleFont, Brushes.Black, 60, 60);
            g.DrawString($"Printer: {printerName}  Time: {DateTime.Now:yyyy-MM-dd HH:mm:ss}", bodyFont, Brushes.DimGray, 60, 110);
            e.HasMorePages = false;
        };
        doc.Print();
    }

    private static (bool Success, int Win32Error) SendJobControl(string printerName, int jobId, int command)
    {
        if (!OpenPrinter(printerName, out var hPrinter, IntPtr.Zero))
            return (false, Marshal.GetLastWin32Error());
        try
        {
            bool ok = SetJob(hPrinter, jobId, 0, IntPtr.Zero, command);
            return (ok, ok ? 0 : Marshal.GetLastWin32Error());
        }
        finally
        {
            ClosePrinter(hPrinter);
        }
    }
}
