using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text;
using PDFSaver.Core.Ipp;
using PDFSaver.Core.Models;
using PDFSaver.Core.Processing;
using PDFSaver.Core.Storage;
using PDFSaver.Core.SystemIntegration;

namespace PDFSaver.Services;

public sealed record ElevatedInstallResult(int ExitCode, string Message);

/// <summary>
/// Handles single-exe elevated --install / --repair / --uninstall actions with protected Program Files self-copy.
/// </summary>
public static class InstallerCli
{
    public static bool HasInstallVerb(string[] args)
        => args.Any(a => a.Equals("--install", StringComparison.OrdinalIgnoreCase)
                      || a.Equals("--repair", StringComparison.OrdinalIgnoreCase)
                      || a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase));

    public static bool IsAdministrator()
    {
        using var id = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(id);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static async Task<ElevatedInstallResult> LaunchElevatedAsync(
        string verb,
        int port,
        string printerName,
        string printerUuid)
    {
        var exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return new ElevatedInstallResult(1, "找不到目前執行檔路徑，無法啟動提權作業。");

        var resultFile = Path.Combine(Path.GetTempPath(), $"printdrop-install-{Guid.NewGuid():N}.txt");
        var args = $"{verb} --port {port.ToString(CultureInfo.InvariantCulture)} " +
                   $"--printer \"{printerName}\" --uuid \"{printerUuid}\" --result-file \"{resultFile}\"";

        try
        {
            var psi = new ProcessStartInfo(exePath, args)
            {
                UseShellExecute = true,
                Verb = "runas",
            };
            using var proc = Process.Start(psi);
            if (proc == null)
                return new ElevatedInstallResult(1, "無法啟動提權程序。");

            await proc.WaitForExitAsync();
            string msg = File.Exists(resultFile)
                ? (await File.ReadAllTextAsync(resultFile, Encoding.UTF8)).Trim()
                : (proc.ExitCode == 0 ? "操作完成。" : $"提權操作失敗（ExitCode={proc.ExitCode}）。");
            return new ElevatedInstallResult(proc.ExitCode, msg);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return new ElevatedInstallResult(1223, "已取消使用者帳戶控制（UAC）授權。");
        }
        catch (Exception ex)
        {
            return new ElevatedInstallResult(1, $"啟動提權安裝失敗：{ex.Message}");
        }
        finally
        {
            if (File.Exists(resultFile))
            {
                try { File.Delete(resultFile); } catch { }
            }
        }
    }

    public static async Task<int> RunAsync(string[] args)
    {
        var opts = ParseOptions(args);
        string verb = args.First(a => a.Equals("--install", StringComparison.OrdinalIgnoreCase)
                                  || a.Equals("--repair", StringComparison.OrdinalIgnoreCase)
                                  || a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase))
                          .ToLowerInvariant();

        var paths = new AppPaths();
        paths.EnsureDirectories();
        var logger = new AppLogger(paths);
        opts.TryGetValue("result-file", out var resultFile);

        try
        {
            if (!IsAdministrator())
            {
                var selfExe = Environment.ProcessPath
                    ?? throw new InvalidOperationException("Cannot determine executable path.");
                var psi = new ProcessStartInfo(selfExe, string.Join(' ', args.Select(QuoteIfNeeded)))
                {
                    UseShellExecute = true,
                    Verb = "runas"
                };
                using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to elevate process.");
                await proc.WaitForExitAsync();
                return proc.ExitCode;
            }

            // Protected path check before executing install/repair mutations
            if (verb is "--install" or "--repair" && !opts.ContainsKey("from-protected") && !opts.ContainsKey("skip-copy"))
            {
                var currentExe = Path.GetFullPath(Environment.ProcessPath ?? "");
                var protectedDir = Path.GetFullPath(paths.InstallRoot).TrimEnd('\\') + "\\";
                if (!currentExe.StartsWith(protectedDir, StringComparison.OrdinalIgnoreCase))
                {
                    logger.Info($"Copying executable from '{currentExe}' into protected '{paths.InstallRoot}' before elevation action.");
                    CopyApplicationToProtectedFolder(currentExe, paths.InstallRoot);

                    var relaunchArgs = string.Join(' ', args.Append("--from-protected").Select(QuoteIfNeeded));
                    var psi = new ProcessStartInfo(paths.InstalledExePath, relaunchArgs)
                    {
                        UseShellExecute = false,
                        WorkingDirectory = paths.InstallRoot
                    };
                    using var proc = Process.Start(psi)
                        ?? throw new InvalidOperationException("Failed to relaunch from protected install directory.");
                    await proc.WaitForExitAsync();
                    return proc.ExitCode;
                }
            }

            var configStore = new ConfigStore(paths);
            var settings = configStore.LoadSettings();
            int port = opts.TryGetValue("port", out var pStr) && int.TryParse(pStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedPort)
                ? parsedPort
                : settings.ListenPort;
            string printerName = opts.TryGetValue("printer", out var prName) && !string.IsNullOrWhiteSpace(prName)
                ? prName
                : settings.PrinterName;
            string printerUuid = opts.TryGetValue("uuid", out var uuid) && !string.IsNullOrWhiteSpace(uuid)
                ? uuid
                : (string.IsNullOrWhiteSpace(settings.PrinterUuid) ? Guid.NewGuid().ToString("D") : settings.PrinterUuid);

            var printerSvc = new PrinterService();

            if (verb == "--uninstall")
            {
                bool removed = printerSvc.RemovePrinter(printerName);
                string msg = removed
                    ? $"已移除印表機「{printerName}」，使用者設定與 PDF 檔案已保留。"
                    : $"找不到印表機「{printerName}」，無需移除（使用者設定與 PDF 檔案已保留）。";
                logger.Info(msg);
                WriteResult(resultFile, msg);
                return 0;
            }

            // --install or --repair
            return await ExecuteInstallOrRepairAsync(
                verb, printerSvc, port, printerName, printerUuid, logger, resultFile);
        }
        catch (Exception ex)
        {
            logger.Error($"InstallerCli ({verb}) failed", ex);
            WriteResult(resultFile, $"失敗：{ex.Message}");
            return 1;
        }
    }

    private static async Task<int> ExecuteInstallOrRepairAsync(
        string verb,
        PrinterService printerSvc,
        int port,
        string printerName,
        string printerUuid,
        AppLogger logger,
        string? resultFile)
    {
        string tempScopeDir = Path.Combine(Path.GetTempPath(), $"PrintDropSelfTest_{Guid.NewGuid():N}");
        IppListenerService? tempListener = null;

        try
        {
            bool usingTempListener = false;
            var selfTestTcs = new TaskCompletionSource<PdfValidationResult>(TaskCreationOptions.RunContinuationsAsynchronously);

            try
            {
                var testPaths = new AppPaths(
                    Path.Combine(tempScopeDir, "cfg"),
                    Path.Combine(tempScopeDir, "work"),
                    Path.Combine(tempScopeDir, "app"));
                testPaths.EnsureDirectories();
                var testStore = new ConfigStore(testPaths);
                var testProfiles = new ProfileManager(testStore);
                testProfiles.UpdateSettings(s =>
                {
                    s.ListenPort = port;
                    s.PrinterName = printerName;
                    s.PrinterUuid = printerUuid;
                });
                var testHistory = new HistoryStore(testPaths.HistoryDbPath);
                var validator = new PdfValidator();

                tempListener = new IppListenerService(testPaths, testProfiles, testHistory, jobId =>
                {
                    var job = testHistory.GetJobById(jobId);
                    if (job != null && File.Exists(job.TempPdfPath))
                    {
                        var val = validator.Validate(job.TempPdfPath);
                        selfTestTcs.TrySetResult(val);
                    }
                    return Task.CompletedTask;
                }, port);
                tempListener.Start();
                usingTempListener = true;
            }
            catch (SocketException)
            {
                // Port already in use: check whether an active PDF-Saver IPP server is already serving it
                bool alive = await ProbeExistingIppServerAsync(port);
                if (!alive)
                {
                    string err = $"連接埠 127.0.0.1:{port} 已被其他程式佔用，請於一般設定更換埠號後重試。";
                    WriteResult(resultFile, err);
                    return 2;
                }
            }

            var existing = printerSvc.GetPrinterInfo(printerName);
            if (existing.Exists)
            {
                if (verb == "--repair" || !string.Equals(existing.DriverName, "Microsoft IPP Class Driver", StringComparison.OrdinalIgnoreCase))
                {
                    logger.Info($"Removing existing printer '{printerName}' (driver={existing.DriverName}) before re-registration.");
                    printerSvc.RemovePrinter(printerName);
                }
            }

            var postCheck = printerSvc.GetPrinterInfo(printerName);
            if (!postCheck.Exists)
            {
                string ippUrl = $"http://localhost:{port}{IppListenerService.PrinterEndpointPath}";
                printerSvc.InstallIppPrinter(printerName, ippUrl);
                logger.Info($"Installed IPP printer '{printerName}' -> {ippUrl}");
            }

            var verified = printerSvc.GetPrinterInfo(printerName);
            if (!verified.Exists || !string.Equals(verified.DriverName, "Microsoft IPP Class Driver", StringComparison.OrdinalIgnoreCase))
            {
                string err = $"印表機註冊驗證失敗（存在={verified.Exists}, 驅動={verified.DriverName ?? "無"}）。";
                WriteResult(resultFile, err);
                return 3;
            }

            if (usingTempListener)
            {
                printerSvc.SendSelfTestPage(printerName, "PrintDrop Install Self-Test");
                var selfTestRes = await selfTestTcs.Task.WaitAsync(TimeSpan.FromSeconds(20));
                if (!selfTestRes.IsValid || selfTestRes.PageCount < 1)
                {
                    string err = $"自測列印驗證失敗：{selfTestRes.ErrorReason ?? "PDF 無效"}";
                    WriteResult(resultFile, err);
                    return 4;
                }
                logger.Info($"Install self-test passed ({selfTestRes.PageCount} page, {selfTestRes.FileSizeBytes} bytes).");
            }

            string okMsg = usingTempListener
                ? $"已完成「{printerName}」安裝與 1 頁列印自測（Microsoft IPP Class Driver，連接埠 {port}）。"
                : $"已完成「{printerName}」安裝／修復（偵測到現有 IPP 監聽服務運行於連接埠 {port}）。";
            WriteResult(resultFile, okMsg);
            return 0;
        }
        finally
        {
            if (tempListener != null)
                await tempListener.DisposeAsync();
            if (Directory.Exists(tempScopeDir))
            {
                try { Directory.Delete(tempScopeDir, recursive: true); } catch { }
            }
        }
    }

    private static async Task<bool> ProbeExistingIppServerAsync(int port)
    {
        try
        {
            var req = BuildGetPrinterAttributesProbe($"http://localhost:{port}{IppListenerService.PrinterEndpointPath}");
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            using var content = new ByteArrayContent(req);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/ipp");
            using var resp = await http.PostAsync($"http://127.0.0.1:{port}{IppListenerService.PrinterEndpointPath}", content);
            if (!resp.IsSuccessStatusCode) return false;
            var bytes = await resp.Content.ReadAsByteArrayAsync();
            await using var ms = new MemoryStream(bytes);
            var parsed = await IppCodec.ReadRequestHeaderAsync(ms, CancellationToken.None);
            return parsed.OperationId == IppCodec.StatusOk
                && (parsed.GetString("printer-make-and-model")?.Contains("PrintDrop", StringComparison.OrdinalIgnoreCase) ?? false);
        }
        catch
        {
            return false;
        }
    }

    private static byte[] BuildGetPrinterAttributesProbe(string uri)
    {
        using var o = new MemoryStream();
        void W16(ushort v) { o.WriteByte((byte)(v >> 8)); o.WriteByte((byte)v); }
        void W32(int v) { o.WriteByte((byte)(v >> 24)); o.WriteByte((byte)(v >> 16)); o.WriteByte((byte)(v >> 8)); o.WriteByte((byte)v); }
        void WAttr(IppAttribute at)
        {
            o.WriteByte(at.Tag);
            var nb = Encoding.UTF8.GetBytes(at.Name);
            W16((ushort)nb.Length); o.Write(nb);
            W16((ushort)at.Value.Length); o.Write(at.Value);
        }

        o.WriteByte(2); o.WriteByte(0);
        W16(IppCodec.OpGetPrinterAttributes);
        W32(1);
        o.WriteByte(IppCodec.GroupOperation);
        WAttr(IppCodec.Charset("attributes-charset", "utf-8"));
        WAttr(IppCodec.NaturalLanguage("attributes-natural-language", "en-us"));
        WAttr(IppCodec.Uri("printer-uri", uri));
        o.WriteByte(IppCodec.GroupEnd);
        return o.ToArray();
    }

    private static void CopyApplicationToProtectedFolder(string sourceExe, string targetDir)
    {
        Directory.CreateDirectory(targetDir);
        string sourceDir = Path.GetDirectoryName(sourceExe) ?? AppContext.BaseDirectory;
        bool isSingleFile = !File.Exists(Path.Combine(sourceDir, "PDFSaver.Core.dll"));

        if (isSingleFile)
        {
            File.Copy(sourceExe, Path.Combine(targetDir, "PrintDrop.exe"), overwrite: true);
            return;
        }

        CopyDirectoryRecursive(sourceDir, targetDir);
    }

    private static void CopyDirectoryRecursive(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);
        foreach (var file in Directory.GetFiles(sourceDir))
        {
            var dest = Path.Combine(targetDir, Path.GetFileName(file));
            File.Copy(file, dest, overwrite: true);
        }
        foreach (var sub in Directory.GetDirectories(sourceDir))
        {
            CopyDirectoryRecursive(sub, Path.Combine(targetDir, Path.GetFileName(sub)));
        }
    }

    private static Dictionary<string, string> ParseOptions(string[] args)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal)) continue;
            string key = args[i][2..];
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                d[key] = args[i + 1];
                i++;
            }
            else
            {
                d[key] = "true";
            }
        }
        return d;
    }

    private static string QuoteIfNeeded(string arg)
        => arg.Contains(' ') ? $"\"{arg}\"" : arg;

    private static void WriteResult(string? resultFile, string message)
    {
        if (string.IsNullOrWhiteSpace(resultFile)) return;
        File.WriteAllText(resultFile, message, new UTF8Encoding(false));
    }
}
