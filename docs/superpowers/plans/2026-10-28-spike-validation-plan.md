# PDF-Saver Spike 驗證計畫（Plan 1 / 共 2+1）

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 實作並執行規格 §15 的 Spike A/B/C/D，產出 findings 文件與抓取架構決策（A 主線 / D 簡化 / LPR fallback / 回設計階段）。

**Architecture:** 一個 throwaway 控制台工具 `SpikeRunner`（.NET 9，子命令式）：TCP RAW listener（A）、印表機管理（WMI + winspool SetJob，C）、Ghostscript 參數矩陣跑者＋PDF 嗅探器（B）、最小 IPP 應答伺服器（D）。spike 的「測試」是**觀察協定**（記錄什麼、判定什麼），不套 TDD；正式 TDD 由 Plan 2 開始。

**Tech Stack:** .NET 9（net9.0-windows）、System.Management（WMI）、winspool.drv P/Invoke、System.Drawing.Printing（送件）、HttpListener（IPP）、TcpListener。

**前置閱讀：** `docs/superpowers/specs/2026-10-21-pdf-saver-design.md`（rev3）§3、§7、§14、§15。
**範圍聲明：** 本計畫只做 Spike。Plan 2（App 主體）視 findings 決策後另立；若 Spike D 通過 → 先寫 rev4 規格再寫 Plan 2。

**本機已核對事實（勿重複驗證）：** Win11 24H2 build 26100；`prnge001.inf`（MS Publisher Color Printer）與 `prnms012.inf`（Microsoft IPP Class）存在；"Standard TCP/IP Port" monitor 已註冊；9100 空閒；未見 WPP 政策鍵；.NET SDK 9.0.304；無 Ghostscript。

**File structure（本計畫建立的全部檔案）：**

```
D:\Project\PDFPrinter\
  .gitignore
  tools\spikes\SpikeRunner\SpikeRunner.csproj
  tools\spikes\SpikeRunner\Program.cs        # 命令分派 + --key 解析 + help
  tools\spikes\SpikeRunner\PrinterAdmin.cs   # WMI 建/刪 port+印表機、工作清單、SetJob、狀態
  tools\spikes\SpikeRunner\Listen.cs         # spike-a TCP RAW listener
  tools\spikes\SpikeRunner\Send.cs           # PrintDocument 送件器
  tools\spikes\SpikeRunner\GsMatrix.cs       # spike-b gs 參數矩陣
  tools\spikes\SpikeRunner\Inspect.cs        # spike-b PDF/PS 嗅探
  tools\spikes\SpikeRunner\IppServer.cs      # spike-d 最小 IPP 伺服器
  spike\fixtures\          # 真實 PSCRIPT5 輸出 fixture（提交進 repo，Plan 2 沿用）
  spike\out\               # 執行輸出（不提交）
  docs\superpowers\specs\2026-10-28-spike-findings.md
```

---

### Task 0: 初始化 repo

- [ ] **Step 1: git init 與 .gitignore**

```powershell
git init
Set-Content .gitignore "bin/`nobj/`n.vs/`n/tools/vendor/`n/spike/out/`n*.user"
```

- [ ] **Step 2: 提交現有規格**

```powershell
git add .gitignore docs/
git commit -m "docs: add PDF-Saver design spec rev3"
```
Expected: `2 files changed`（.gitignore + spec）。

---

### Task 1: SpikeRunner 骨架

**Files:**
- Create: `tools/spikes/SpikeRunner/SpikeRunner.csproj`
- Create: `tools/spikes/SpikeRunner/Program.cs`

- [ ] **Step 1: 建立專案檔**

`tools/spikes/SpikeRunner/SpikeRunner.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0-windows</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <InvariantGlobalization>false</InvariantGlobalization>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="System.Management" Version="9.0.0" />
    <PackageReference Include="System.Drawing.Common" Version="9.0.0" />
  </ItemGroup>
</Project>
```

- [ ] **Step 2: 寫分派器**

`tools/spikes/SpikeRunner/Program.cs`:

```csharp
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
            if (!argv[i].StartsWith("--") || i + 1 >= argv.Length) continue;
            d[argv[i][2..]] = argv[i + 1];
            i++;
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
        " setup --printer <p> --port-name <n> [--host 127.0.0.1] [--port 9100] [--driver \"MS Publisher Color Printer\"] [--snmp true|false]\n" +
        " teardown --printer <p> --port-name <n> | deleteport --port-name <n>\n" +
        " listen --port 9100 --out %TEMP%\\spike-a\n" +
        " send --printer <p> [--pages 1] [--content text|image|cjk] [--landscape]\n" +
        " jobs/status --printer <p> | restart|cancel --printer <p> --job <id>\n" +
        " matrix --gs <exe> --fixtures <dir> --out <dir> [--timeout 120]\n" +
        " inspect --file <pdf-or-ps> | heads --dir <psdir> | ipplist --port 631 --out <dir>");
}
```

- [ ] **Step 3: 建置確認**

Run: `dotnet build tools/spikes/SpikeRunner -c Debug`
Expected: `Build succeeded. 0 Warning(s) 0 Error(s)`

- [ ] **Step 4: Commit**

```powershell
git add tools/
git commit -m "feat(spike): SpikeRunner skeleton with command dispatch"
```

---

### Task 2: PrinterAdmin（WMI port/印表機 + winspool SetJob）

**Files:**
- Create: `tools/spikes/SpikeRunner/PrinterAdmin.cs`

- [ ] **Step 1: 實作**

```csharp
using System.Management;
using System.Runtime.InteropServices;

namespace SpikeRunner;

public static class PrinterAdmin
{
    public const int JOB_CONTROL_RESTART = 11;
    public const int JOB_CONTROL_CANCEL = 3;

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool OpenPrinter(string pPrinterName, out IntPtr phPrinter, IntPtr pDefault);
    [DllImport("winspool.drv", SetLastError = true)]
    static extern bool SetJob(IntPtr hPrinter, int JobId, int Level, IntPtr pJob, int Command);
    [DllImport("winspool.drv", SetLastError = true)]
    static extern bool ClosePrinter(IntPtr hPrinter);

    static ManagementScope Cim()
    {
        var s = new ManagementScope(@"\\localhost\root\cimv2");
        s.Connect();
        return s;
    }

    public static void Setup(Dictionary<string, string> a)
    {
        var portName = Program.A(a, "port-name", "PDFSaver-SPK");
        var printer = Program.A(a, "printer", "PDF-Saver-Spike");
        var host = Program.A(a, "host", "127.0.0.1");
        var portNumber = int.Parse(Program.A(a, "port", "9100"));
        var driver = Program.A(a, "driver", "MS Publisher Color Printer");
        var snmp = bool.Parse(Program.A(a, "snmp", "false"));

        CreateTcpPort(portName, host, portNumber, snmp);
        Program.Log($"PORT created {portName} -> {host}:{portNumber} raw snmp={snmp}");
        CreatePrinter(printer, driver, portName);
        Program.Log($"PRINTER created {printer} (driver={driver}, port={portName})");
    }

    static void CreateTcpPort(string name, string host, int portNumber, bool snmp)
    {
        using var scope = Cim();
        using var cls = new ManagementClass(scope, new ManagementPath("Win32_TCPIPPrinterPort"), null);
        using var inst = cls.CreateInstance();
        inst["Name"] = name;
        inst["HostAddress"] = host;
        inst["PortNumber"] = (uint)portNumber;
        inst["Protocol"] = 1; // 1=RAW 2=LPR
        inst["SNMPEnabled"] = snmp;
        inst.Put();
    }

    static void CreatePrinter(string name, string driver, string port)
    {
        using var scope = Cim();
        using var cls = new ManagementClass(scope, new ManagementPath("Win32_Printer"), null);
        using var setting = cls.CreateInstance();
        setting["Name"] = name;
        setting["DriverName"] = driver;
        setting["PortName"] = port;
        setting["PrintProcessor"] = "winprint";
        setting["DataType"] = "RAW";
        var p = cls.GetMethodParameters("AddPrinter");
        p["Setting"] = setting;
        using var r = cls.InvokeMethod("AddPrinter", p, null);
        var rv = Convert.ToInt32(r["ReturnValue"]);
        if (rv != 0) throw new InvalidOperationException($"AddPrinter ReturnValue={rv} (0=success)");
    }

    public static void Teardown(Dictionary<string, string> a)
    {
        DeletePrinterOnly(a);
        DeletePort(a);
    }

    static bool Exists(string path)
    {
        try { using var o = new ManagementObject(path); o.Get(); return true; }
        catch { return false; }
    }

    public static void DeletePrinterOnly(Dictionary<string, string> a)
    {
        var printer = Program.A(a, "printer", "PDF-Saver-Spike");
        var path = $"Win32_Printer.Name=\"{printer}\"";
        if (!Exists(path)) { Program.Log($"PRINTER not found, skip delete: {printer}"); return; }
        using var mo = new ManagementObject(path);
        mo.Delete();
        Program.Log($"PRINTER deleted {printer}");
    }

    public static void DeletePort(Dictionary<string, string> a)
    {
        var portName = Program.A(a, "port-name", "PDFSaver-SPK");
        var path = $"Win32_TCPIPPrinterPort.Name=\"{portName}\"";
        if (!Exists(path)) { Program.Log($"PORT not found, skip delete: {portName}"); return; }
        using var mo = new ManagementObject(path);
        mo.Delete();
        Program.Log($"PORT deleted {portName}");
    }

    public static void PrintJobs(Dictionary<string, string> a)
    {
        var printer = Program.A(a, "printer", "PDF-Saver-Spike");
        using var en = new ManagementObjectSearcher(
            $"SELECT * FROM Win32_PrintJob WHERE Name LIKE '{printer},%'");
        int n = 0;
        foreach (ManagementObject j in en.Get())
        {
            n++;
            var submitted = j["SubmitTime"] != null
                ? ManagementDateTimeConverter.ToDateTime((string)j["SubmitTime"]).ToString("HH:mm:ss")
                : "?";
            Program.Log($"JOB id={j["JobId"]} status={j["JobStatus"]} size={j["Size"]} " +
                        $"pages={j["TotalPages"]}/{j["PagesPrinted"]} submitted={submitted} name={j["Name"]}");
        }
        if (n == 0) Program.Log("JOBS none (queue empty)");
    }

    public static void PrintStatus(Dictionary<string, string> a)
    {
        var printer = Program.A(a, "printer", "PDF-Saver-Spike");
        using var mo = new ManagementObject($"Win32_Printer.Name=\"{printer}\"");
        mo.Get();
        Program.Log($"STATUS workOffline={mo["WorkOffline"]} extended={mo["ExtendedPrinterStatus"]} " +
                    $"printerStatus={mo["PrinterStatus"]} detection={mo["DetectionStatus"]} " +
                    $"default={mo["Default"] != null && (bool)mo["Default"]}");
        try { Program.Log($"STATUS enableBidi property probe -> {mo.GetPropertyValue("EnableBIDI") ?? "(null/not-present)"}"); }
        catch (Exception ex) { Program.Log($"STATUS enableBidi NOT AVAILABLE via WMI: {ex.GetType().Name}"); }
    }

    public static void JobControl(Dictionary<string, string> a, int command)
    {
        var printer = Program.A(a, "printer", "PDF-Saver-Spike");
        var jobId = int.Parse(Program.A(a, "job", "0"));
        if (!OpenPrinter(printer, out var h, IntPtr.Zero))
            throw new InvalidOperationException($"OpenPrinter failed err={Marshal.GetLastWin32Error()}");
        try
        {
            var ok = SetJob(h, jobId, 0, IntPtr.Zero, command);
            Program.Log($"JOBCONTROL cmd={command} job={jobId} ok={ok} err={(ok ? 0 : Marshal.GetLastWin32Error())}");
        }
        finally { ClosePrinter(h); }
    }
}
```

注意（執行者在 findings 記錄）：
- `Setup`/`Teardown`/`DeletePort` 需**系統管理員**（WMI port/printer 寫入）。`PrintJobs`/`PrintStatus`/`JobControl` 必須在**一般權限**可用（這是 Spike C 的核心驗證點）。
- `EnableBIDI` WMI 屬性存在與否由 `PrintStatus` 探測記錄（不假設）。

- [ ] **Step 2: 建置**

Run: `dotnet build tools/spikes/SpikeRunner -c Debug`
Expected: `Build succeeded`

- [ ] **Step 3: Commit**

```powershell
git add tools/spikes/SpikeRunner/PrinterAdmin.cs
git commit -m "feat(spike): printer admin via WMI + winspool SetJob"
```

---

### Task 3: Listen（spike-a RAW listener）

**Files:**
- Create: `tools/spikes/SpikeRunner/Listen.cs`

- [ ] **Step 1: 實作**

```csharp
using System.Diagnostics;
using System.Net.Sockets;

namespace SpikeRunner;

public static class Listen
{
    public static async Task Run(Dictionary<string, string> a)
    {
        var port = int.Parse(Program.A(a, "port", "9100"));
        var outDir = Program.P(Program.A(a, "out", @"%TEMP%\spike-a"));
        Directory.CreateDirectory(outDir);
        var log = Path.Combine(outDir, "session.log");

        var listener = new TcpListener(System.Net.IPAddress.Loopback, port);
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
            var eofTail = FindTailMarker(tail, tailFilled >= 64 ? 64 : tailFilled);
            Program.Log($"CLOSED seq={seq:D3} bytes={total} magic={magic} tail={eofTail} " +
                        $"dur={sw.ElapsedMilliseconds}ms file={Path.GetFileName(path)}");
            File.AppendAllText(log,
                $"CLOSED seq={seq:D3} bytes={total} magic={magic} tail={eofTail} " +
                $"dur={sw.ElapsedMilliseconds}ms file={Path.GetFileName(path)}{Environment.NewLine}");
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

    static string FindTailMarker(byte[] t, int len)
    {
        var s = System.Text.Encoding.Latin1.GetString(t, 0, len);
        if (s.Contains("%%EOF")) return "has-%%EOF";
        if (s.Contains('\x04')) return "has-CtrlD";
        return "no-eof-marker";
    }
}
```

- [ ] **Step 2: 建置＋煙測**

Run: `dotnet build tools/spikes/SpikeRunner -c Debug`
然後開終端機 A：`dotnet run --project tools/spikes/SpikeRunner -- listen --port 9100 --out spike\out\listen`
開終端機 B：`powershell -Command "$c=New-Object Net.Sockets.TcpClient('127.0.0.1',9100);$s=$c.GetStream();$b=[Text.Encoding]::ASCII.GetBytes('%!PS-TEST');$s.Write($b,0,$b.Length);$c.Close()"`
Expected（終端機 A）：一行 `CLOSED seq=001 bytes=7 magic=%!PS tail=no-eof-marker ...`

- [ ] **Step 3: Commit**

```powershell
git add tools/spikes/SpikeRunner/Listen.cs
git commit -m "feat(spike): raw tcp listener with magic/tail classification"
```

---

### Task 4: Send（PrintDocument 送件器）

**Files:**
- Create: `tools/spikes\SpikeRunner\Send.cs`

- [ ] **Step 1: 實作**

```csharp
using System.Drawing;
using System.Drawing.Printing;

namespace SpikeRunner;

public static class Send
{
    public static void Run(Dictionary<string, string> a)
    {
        var printer = Program.A(a, "printer", "PDF-Saver-Spike");
        int pages = int.Parse(Program.A(a, "pages", "1"));
        var content = Program.A(a, "content", "text");
        var landscape = a.ContainsKey("landscape");

        var doc = new PrintDocument();
        doc.PrinterSettings.PrinterName = printer;
        if (landscape) doc.DefaultPageSettings.Landscape = true;
        int done = 0;
        var rnd = new Random(42);

        doc.PrintPage += (s, e) =>
        {
            done++;
            var g = e.Graphics!;
            float y = 40;
            using var font = new Font("Microsoft JhengHei", 20);
            g.DrawString($"PDFSaver SPIKE page {done}/{pages} content={content} " +
                         $"rand={rnd.Next(100000)} 中文測試 壹貳參肆", font, Brushes.Black, 40, y);
            y += 60;
            if (content is "image" or "cjk")
            {
                for (int i = 0; i < 30; i++)
                    g.FillRectangle(Brushes.Navy, rnd.Next(50, 400), (int)y + rnd.Next(300),
                        rnd.Next(10, 80), rnd.Next(10, 80));
                if (content == "cjk")
                    using (var big = new Font("Microsoft JhengHei", 48))
                        g.DrawString("繁中使用日語漢字測試", big, Brushes.DarkRed, 40, (int)y + 100);
            }
            e.HasMorePages = done < pages;
        };

        Program.Log($"SEND printer={printer} pages={pages} content={content} landscape={landscape}");
        doc.Print();
        Program.Log($"SEND-DONE pages-sent={done}");
    }
}
```

- [ ] **Step 2: 建置**

Run: `dotnet build tools/spikes/SpikeRunner -c Debug` → `Build succeeded`

- [ ] **Step 3: Commit**

```powershell
git add tools/spikes/SpikeRunner/Send.cs
git commit -m "feat(spike): printdocument sender for fixtures and bursts"
```

---

### Task 5: 執行 Spike A（抓取層）

**Files:**
- Create: `spike\fixtures\spike-a\session.log`（複製 listener 日誌）、`spike\out\spike-a-notes.md`（觀察紀錄）

這是**觀察協定**任務，依序執行並記錄，不做代碼變更。

- [ ] **Step 1: 驅動入列（一次性，系統管理員終端機）**

```powershell
Add-PrinterDriver "MS Publisher Color Printer"
Get-PrinterDriver -Name "MS Publisher Color Printer" | Format-List Name,Version
```
Expected: `Version : 3`，無錯誤。若此步失敗 → 立即記 findings「驅動不可用」，跳 Task 9 決策。

- [ ] **Step 2: 建立 spike 印表機（系統管理員終端機）**

```powershell
dotnet run --project tools/spikes/SpikeRunner -- setup --port-name PDFSaver-SPK --printer PDF-Saver-Spike --port 9100
```
Expected: `PORT created ...` + `PRINTER created ...`
若 `AddPrinter ReturnValue!=0` → 記錄 retcode 於 findings。

- [ ] **Step 3: 連續三連發**

終端機 A（一般權限）：`dotnet run --project tools/spikes/SpikeRunner -- listen --port 9100 --out spike\out\listen`
終端機 B（連續执行三次，中間不等待）：
```powershell
dotnet run --project tools/spikes/SpikeRunner -- send --printer PDF-Saver-Spike --content text --pages 2
dotnet run --project tools/spikes/SpikeRunner -- send --printer PDF-Saver-Spike --content cjk --pages 1
dotnet run --project tools/spikes/SpikeRunner -- send --printer PDF-Saver-Spike --content image --pages 1
```
**記錄**（copy 進 spike-a-notes.md）：三個 `CLOSED` 行的 bytes/magic/tail/dur、spooler 端 `jobs` 是否曾同時出現 >1 工作。
**判定**：恰好 3 個獨立檔、大小 >0、magic 為 `%-PJL` 或 `%!PS`、無檔案交錯（`heads --dir` 檢查每檔開頭各自獨立）。

- [ ] **Step 4: 保留 fixture**

```powershell
New-Item -ItemType Directory -Force spike\fixtures\spike-a | Out-Null
Copy-Item spike\out\listen\*.ps spike\fixtures\spike-a\
Copy-Item spike\out\listen\session.log spike\fixtures\spike-a\
```

- [ ] **Step 5: SNMP/SMART 干擾矩陣**

```powershell
# 系統管理員：另建一個開 SNMP 的 port + 印表機
dotnet run --project tools/spikes/SpikeRunner -- setup --port-name PDFSaver-SPK2 --printer PDF-Saver-Spike2 --port 9100 --snmp true
```
起 listener，送 1 份到 `PDF-Saver-Spike2`。**記錄**：工作開始延遲（送出到 CLOSED 的秒數，對比 Step 3 基線）、`jobs` 中是否長時間 `Pending`。完後 `deleteport --port-name PDFSaver-SPK2`（先 `teardown` 的印表機部分手動：`Remove-Printer -Name PDF-Saver-Spike2` 管理員）。
**判定**：SNMP=true 造成 >30 秒延遲或卡死 → 記錄「生產必須 SNMP=false」；否則記錄無影響。

- [ ] **Step 6: Refused／離線／重送協定（Spike A 核心）**

1. 停 listener（Ctrl-C）。
2. `send --content text --pages 1` 一次，記當下時間。
3. 輪詢記錄（每 2 秒，共 5 分鐘；輸出整段存檔）：
```powershell
1..150 | ForEach-Object { dotnet run --project tools/spikes/SpikeRunner -- jobs --printer PDF-Saver-Spike; dotnet run --project tools/spikes/SpikeRunner -- status --printer PDF-Saver-Spike; Start-Sleep 2 }
```
4. 若印表機出現 `workOffline=True`：**不要**手動干預，繼續觀察 5 分鐘。
5. 重新起 listener，再觀察 10 分鐘。**記錄**：工作是否在**未下 `restart`** 下自動送達（CLOSED 出現）。
6. 若 15 分鐘未送達 → `jobs` 取 JobId → `restart --printer PDF-Saver-Spike --job <id>` → **記錄** `JOBCONTROL ... ok=` 與是否隨後送達。

**判定（填 findings）**：
- 自動重試成功 → findings 記「StartupRecovery 的手動 RESTART 可移除，保留為保險」。
- 必須手動 RESTART → 記「重送間隔與行為」。
- 印表機被標 Offline 且 listener 上線後不自癒 → 記「生產需主動 RESTART／清 Offline」。

- [ ] **Step 7: 清理＋Commit**

系統管理員：`dotnet run --project tools/spikes/SpikeRunner -- teardown --printer PDF-Saver-Spike --port-name PDFSaver-SPK`

```powershell
git add spike/fixtures
git commit -m "test(spike): spike A raw captures + observations"
```

---

### Task 6: 執行 Spike C（印表機管理 API，一般權限驗證）

- [ ] **Step 1: 一般權限（非管理員終端機）執行全部讀／控制路徑**

重建印表機（管理員做一次，Task 5 Step 2），然後在**一般權限**依序執行並記錄每個 exit code：
```powershell
dotnet run --project tools/spikes/SpikeRunner -- jobs --printer PDF-Saver-Spike    # $LASTEXITCODE
dotnet run --project tools/spikes/SpikeRunner -- status --printer PDF-Saver-Spike
dotnet run --project tools/spikes/SpikeRunner -- send --printer PDF-Saver-Spike
# 取 JobId 後（趁佇列有工作或保留文件時）：
dotnet run --project tools/spikes/SpikeRunner -- restart --printer PDF-Saver-Spike --job <id>
dotnet run --project tools/spikes/SpikeRunner -- cancel --printer PDF-Saver-Spike --job <id>
```
Expected: `jobs/status/restart/cancel` 全部 exit=0（`cancel` 對已消失工作回 err 屬正常，記錄 win32 err 碼即可）。
**判定**：任何一個需提權 → findings 記錄並標記「Plan 2 架構需調整（工作 watcher 必須跑在提權環境）」。

- [ ] **Step 2: 記錄 EnableBIDI 探測結果與 BIDI 對 RAW 流影響**

`status` 輸出中的 `enableBidi property probe` 行存入 findings；同時註記 Task 5 全程（BIDI 預設開）工作是否順暢。若順暢 → findings 記「Plan 2 可不處理 BIDI，僅 Repair 時顯示狀態」。

- [ ] **Step 3: findings 記錄**

Plan 2 管理層結論（寫進 findings 草稿）：port/印表機 CRUD = WMI（僅安裝期提權）；佇列讀取＋RESTART/CANCEL = winspool（一般權限）；**不使用 PowerShell 子程序**。

- [ ] **Step 4: Commit**

```powershell
git commit -am "test(spike): spike C normal-privilege printer management validation"
```

---

### Task 7: 執行 Spike B（Ghostscript 參數矩陣）

**Files:**
- Create: `tools/spikes/SpikeRunner/GsMatrix.cs`、`tools/spikes/SpikeRunner/Inspect.cs`
- Create: `spike\fixtures\spike-b\`（新 fixture：橫向、100 頁）

- [ ] **Step 1: 寫 GsMatrix.cs**

```csharp
using System.Diagnostics;
using System.Text;

namespace SpikeRunner;

public static class GsMatrix
{
    record Combo(string Name, string[] Stage1, string[]? Stage2 = null);

    static readonly Combo[] Combos =
    {
        new("raw", Array.Empty<string>()),
        new("fitA4", new[]{"-dFIXEDMEDIA","-dPSFitPage","-dDEVICEWIDTHPOINTS=595.28","-dDEVICEHEIGHTPOINTS=841.89"}),
        new("fitA4autorot", new[]{"-dFIXEDMEDIA","-dPSFitPage","-dDEVICEWIDTHPOINTS=595.28","-dDEVICEHEIGHTPOINTS=841.89","-dAutoRotatePages=/Auto"}),
        new("fitLetter", new[]{"-dFIXEDMEDIA","-dPSFitPage","-dDEVICEWIDTHPOINTS=612","-dDEVICEHEIGHTPOINTS=792"}),
        new("2stageA4", Array.Empty<string>(),
            new[]{"-dFIXEDMEDIA","-dPDFFitPage","-dDEVICEWIDTHPOINTS=595.28","-dDEVICEHEIGHTPOINTS=841.89"}),
        new("gray", new[]{"-dColorConversionStrategy=/Gray","-dProcessColorModel=/DeviceGray"}),
        new("noembed", new[]{"-dEmbedAllFonts=false"}),
        new("jpeg300", new[]{"-dColorImageFilter=/DCTEncode","-dColorImageResolution=300"}),
    };

    public static void Run(Dictionary<string, string> a)
    {
        var gs = Program.P(Program.A(a, "gs", @"tools\vendor\gs\gs\bin\gswin64c.exe"));
        var fixtures = Program.P(Program.A(a, "fixtures", @"spike\fixtures"));
        var outDir = Program.P(Program.A(a, "out", @"spike\out\matrix"));
        var timeoutMs = int.Parse(Program.A(a, "timeout", "120")) * 1000;
        Directory.CreateDirectory(outDir);
        var csv = Path.Combine(outDir, "matrix.csv");
        if (!File.Exists(csv)) File.WriteAllText(csv, "fixture,combo,exit,bytes,seconds\n");

        foreach (var f in Directory.GetFiles(fixtures, "*.ps", SearchOption.AllDirectories))
        {
            string tag = Path.GetFileNameWithoutExtension(f);
            foreach (var c in Combos)
            {
            string finalPath = Path.Combine(outDir, $"{tag}.{c.Name}.pdf");
            int exit; double sec;
            if (c.Stage2 == null)
            {
                (exit, _, sec, _) = RunGs(gs, c.Stage1, f, finalPath, timeoutMs);
            }
            else
            {
                var mid = Path.Combine(outDir, $"{tag}.{c.Name}.stage1.pdf");
                (exit, _, sec, _) = RunGs(gs, c.Stage1, f, mid, timeoutMs);
                if (exit == 0)
                    (exit, _, sec, _) = RunGs(gs, c.Stage2!, mid, finalPath, timeoutMs);
            }
            var bytes = File.Exists(finalPath) ? new FileInfo(finalPath).Length : 0;
                var line = $"{tag},{c.Name},{exit},{bytes},{sec:F1}";
                Program.Log("MATRIX " + line);
                File.AppendAllText(csv, line + Environment.NewLine);
            }
        }
        Program.Log($"DONE csv={csv}");
    }

    static (int, long, double, string) RunGs(string gs, string[] extra, string input,
        string output, int timeoutMs)
    {
        if (File.Exists(output)) File.Delete(output);
        var psi = new ProcessStartInfo(gs)
        { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var x in new[] { "-dSAFER", "-dBATCH", "-dNOPAUSE", "-dQUIET", "-sDEVICE=pdfwrite" })
            psi.ArgumentList.Add(x);
        foreach (var x in extra) psi.ArgumentList.Add(x);
        psi.ArgumentList.Add($"-sOutputFile={output}");
        psi.ArgumentList.Add(input);
        var sw = Stopwatch.StartNew();
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEnd();
        if (!p.WaitForExit(timeoutMs))
        {
            try { p.Kill(true); } catch { }
            return (-1, 0, sw.Elapsed.TotalSeconds, "TIMEOUT-KILLED");
        }
        return (p.ExitCode, File.Exists(output) ? new FileInfo(output).Length : 0,
                sw.Elapsed.TotalSeconds, err);
    }
}
```

- [ ] **Step 2: 寫 Inspect.cs**

```csharp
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
        if (s.StartsWith("%PDF"))
        {
            var mboxes = Regex.Matches(s, @"/MediaBox\s*\[([^\]]+)\]");
            foreach (Match m in mboxes)
            {
                var v = m.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                    .Select(double.Parse).ToArray();
                Program.Log($"MEDIABOX {v[2]:F1}x{v[3]:F1}pt = {v[2] * 25.4 / 72:F1}x{v[3] * 25.4 / 72:F1}mm");
            }
            Program.Log($"COUNT {Regex.Match(s, @"/Count\s+(\d+)").Groups[1].Value}");
            Program.Log($"TYPE3={s.Contains("/Subtype /Type3") || s.Contains("/Subtype/Type3")} " +
                        $"TTF={s.Contains("/Subtype /TrueType")} TYPE1={s.Contains("/Subtype /Type1")}");
        }
        else
        {
            Program.Log("NOT-PDF first8=" + BitConverter.ToString(bytes, 0, Math.Min(8, bytes.Length)));
        }
        // 超過 regex 未命中時（物件流壓縮）：記錄「需人工以開啟器覆核」
        if (s.StartsWith("%PDF") && !s.Contains("/MediaBox"))
            Program.Log("WARN no uncompressed /MediaBox found - verify visually");
    }

    public static void Heads(Dictionary<string, string> a)
    {
        var dir = Program.P(Program.A(a, "dir", @"spike\fixtures"));
        foreach (var f in Directory.GetFiles(dir, "*.ps", SearchOption.AllDirectories))
        {
            Program.Log($"--- {Path.GetFileName(f)} ({new FileInfo(f).Length} B)");
            var head = new byte[Math.Min(4096, new FileInfo(f).Length)];
            using (var fs = File.OpenRead(f)) fs.ReadExactly(head);
            foreach (var line in Encoding.Latin1.GetString(head).Split('\n')
                         .Where(l => l.TrimStart().StartsWith("%%")))
                Program.Log("    " + line.TrimEnd());
        }
    }
}
```

- [ ] **Step 3: 建置＋取得釘選版 Ghostscript（不落 repo）**

```powershell
dotnet build tools/spikes/SpikeRunner -c Debug
New-Item -ItemType Directory -Force tools\vendor | Out-Null
$rel = Invoke-RestMethod "https://api.github.com/repos/ArtifexSoftware/ghostpdl-downloads/releases/latest"
$asset = $rel.assets | Where-Object { $_.name -match 'w64\.zip$' } | Select-Object -First 1
Write-Host "downloading $($asset.name)"
Invoke-WebRequest $asset.browser_download_url -OutFile tools\vendor\gs.zip
Expand-Archive tools\vendor\gs.zip tools\vendor\gs -Force
(Get-ChildItem tools\vendor\gs -Recurse -Filter gswin64c.exe).FullName
& (Get-ChildItem tools\vendor\gs -Recurse -Filter gswin64c.exe | Select-Object -First 1) --version
```
Expected: 列印出 `10.xx` 版號。把**確切版號與檔名寫進 findings**（釘選記錄）。把上面那行 `Program::Log` 註解刪掉再執行（此行僅提示文字，非代碼）。

- [ ] **Step 4: 產生新 fixture（經真實驅動路徑）**

重跑 Task 5 Step 2 建印表機（若已 teardown）、起 listener，然後：
```powershell
dotnet run --project tools/spikes/SpikeRunner -- send --printer PDF-Saver-Spike --content text --pages 1 --landscape
dotnet run --project tools/spikes/SpikeRunner -- send --printer PDF-Saver-Spike --content cjk --pages 100
```
`Copy-Item spike\out\listen\*.ps spike\fixtures\spike-b\ -Force`（先建目錄；檔名改成 `landscape-text.ps`、`cjk100p.ps`，連同 spike-a 的三個檔都留在 `spike\fixtures`）。

- [ ] **Step 5: 跑矩陣**

```powershell
dotnet run --project tools/spikes/SpikeRunner -- matrix --gs tools\vendor\gs\gs-10.xx\bin\gswin64c.exe --fixtures spike\fixtures --out spike\out\matrix
```
（`gs-10.xx` 以 Step 3 實際解壓路徑為準。）
Expected: 每個 fixture×combo 一行 `MATRIX <tag>,<combo>,0,<bytes>,<sec>`；exit 非 0 者記錄 stderr。

- [ ] **Step 6: 嗅探＋判定（填 findings）**

對 `spike\out\matrix\*.pdf` 逐一 `inspect --file <pdf>`；對 `spike\fixtures` 跑 `heads --dir`。**必須記錄的判定**：
1. `fitA4`：MediaBox ≈ 595×842pt？（是 → §7.2 單階段 `-dPSFitPage` 成立）
2. `fitLetter`：≈612×792pt？
3. `landscape-text.ps` 的 `fitA4` 輸出：橫頁在直 A4 下的實際表現（MediaBox 與人工開檔檢查縮放方向）→ 記錄混合頁限制描述。
4. `fitA4autorot`：橫頁是否被旋轉成滿版？（決定 `orientation:"auto"` 語意可行否）
5. `cjk100p` 的 `raw`/`fitA4`：`TYPE3=True`？（是 → rev3 §7.2 CJK 風險成立，記錄並評估檔案大小/渲染速度代價）
6. `2stageA4` vs `fitA4`：同 fixture 檔案大小對比（雙重 distill 代價量化）。
7. `gray`：人工開檔確認灰階；`noembed`：字體是否仍可用（TrueType 系統字嵌入取代）。
8. `heads` 輸出有無 `%%Title:`（決定 `{doc}` 主來源）。
9. gs `--version` 與全部 combo 的 exit/bytes 表 → 粘進 findings。

- [ ] **Step 7: Commit**

```powershell
git add tools/spikes/SpikeRunner/GsMatrix.cs tools/spikes/SpikeRunner/Inspect.cs spike/fixtures
git commit -m "feat(spike): gs parameter matrix runner, pdf inspector, spike B fixtures"
git commit -am "test(spike): spike B matrix observations"
```

---

### Task 8: 執行 Spike D（IPP 路線可行性）

**Files:**
- Create: `tools/spikes/SpikeRunner/IppServer.cs`

- [ ] **Step 1: 寫最小 IPP 伺服器（含真實屬性解析）**

```csharp
using System.Net;
using System.Text;

namespace SpikeRunner;

public static class IppServer
{
    record Attr(byte Tag, string Name, byte[] Value);
    static Attr Text(string n, string v) => new(0x41, n, Encoding.UTF8.GetBytes(v));
    static Attr Keyword(string n, string v) => new(0x44, n, Encoding.UTF8.GetBytes(v));
    static Attr Uri(string n, string v) => new(0x45, n, Encoding.UTF8.GetBytes(v));
    static Attr Int(string n, int v) => new(0x21, n, Be(v));
    static Attr Enum(string n, int v) => new(0x23, n, Be(v));
    static Attr Bool(string n, bool v) => new(0x22, n, new[] { (byte)(v ? 1 : 0) });
    static IEnumerable<Attr> Enums(string n, int[] vs)
    {
        bool first = true;
        foreach (var v in vs) { yield return new Attr(0x23, first ? n : "", Be(v)); first = false; }
    }
    static byte[] Be(int v) => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };

    public static async Task Run(Dictionary<string, string> a)
    {
        var port = int.Parse(Program.A(a, "port", "631"));
        var outDir = Program.P(Program.A(a, "out", @"spike\out\ipp"));
        Directory.CreateDirectory(outDir);
        var hl = new HttpListener();
        hl.Prefixes.Add($"http://localhost:{port}/");
        hl.Start();
        Program.Log($"IPP listening http://localhost:{port}/printers/PDFDirect -> {outDir} " +
                    "(需管理員或 netsh http add urlacl)");
        int jobId = 0; int lastJobId = 0;
        while (true)
        {
            var ctx = await hl.GetContextAsync();
            _ = Task.Run(() =>
            {
                try { Handle(ctx, outDir, ref jobId, ref lastJobId); }
                catch (Exception ex) { Program.Log("IPP-ERR " + ex.Message); try { ctx.Response.Abort(); } catch { } }
            });
        }
    }

    static void Handle(HttpListenerContext ctx, string outDir, ref int jobId, ref int lastJobId)
    {
        using var ms = new MemoryStream();
        ctx.Request.InputStream.CopyTo(ms);
        var body = ms.ToArray();
        var br = new BinaryReader(new MemoryStream(body));
        br.ReadByte(); br.ReadByte();               // version
        ushort op = U16(br); int reqId = I32(br);
        var attrs = ReadAttrs(br);
        long docStart = br.BaseStream.Position;
        Program.Log($"IPP op=0x{op:X4} reqId={reqId} attrs={attrs.Count}");
        foreach (var (n, v) in attrs) if (n.Length > 0) Program.Log($"    {n} = {v}");

        switch (op)
        {
            case 0x000B: // Get-Printer-Attributes
                Respond(ctx, reqId, PrinterAttrs());
                break;
            case 0x0002: // Print-Job
            {
                ++jobId; lastJobId = jobId;
                var doc = body.AsSpan((int)docStart).ToArray();
                var path = Path.Combine(outDir, $"ippjob-{jobId}_{DateTime.Now:HHmmss}.bin");
                File.WriteAllBytes(path, doc);
                var magic = doc.Length >= 4 && doc[0] == '%' && doc[1] == 'P' && doc[2] == 'D' && doc[3] == 'F'
                    ? "%PDF" : doc.Length >= 2 && doc[0] == '%' && doc[1] == '!' ? "%!PS" : "other";
                var dfmt = attrs.FirstOrDefault(x => x.n == "document-format").v ?? "(absent)";
                Program.Log($"PRINT-JOB id={jobId} bytes={doc.Length} magic={magic} " +
                            $"document-format={dfmt} file={Path.GetFileName(path)}");
                Respond(ctx, reqId, JobAttrs(jobId, 3));
                break;
            }
            case 0x0009: // Get-Job-Attributes
                Respond(ctx, reqId, JobAttrs(lastJobId == 0 ? 1 : lastJobId, 9));
                break;
            case 0x000A: // Get-Jobs
                Respond(ctx, reqId, new List<Attr> { Text("attributes-charset", "utf-8"),
                    Text("attributes-natural-language", "en-us") });
                break;
            case 0x0004: // Validate-Job
                Respond(ctx, reqId, new List<Attr> { Text("attributes-charset", "utf-8"),
                    Text("attributes-natural-language", "en-us") });
                break;
            default:
                RespondStatus(ctx, reqId, 0x0501); // server-error-operation-not-supported
                Program.Log($"IPP unsupported op 0x{op:X4} (client may retry or surface error)");
                break;
        }
    }

    static List<(string n, string v)> ReadAttrs(BinaryReader br)
    {
        var list = new List<(string, string)>();
        if (br.BaseStream.Position >= br.BaseStream.Length) return list;
        if (br.ReadByte() != 0x01) return list; // operation-attributes tag
        while (br.BaseStream.Position < br.BaseStream.Length)
        {
            byte tag = br.ReadByte();
            if (tag == 0x03) break; // end-of-attributes
            ushort nameLen = U16(br);
            string name = Encoding.UTF8.GetString(br.ReadBytes(nameLen));
            ushort vLen = U16(br);
            var val = br.ReadBytes(vLen);
            string s = tag switch
            {
                0x21 => I32BE(val).ToString(), 0x22 => (val.Length > 0 && val[0] == 1).ToString(),
                0x23 => I32BE(val).ToString(),
                0x41 or 0x44 or 0x45 => Encoding.UTF8.GetString(val),
                _ => BitConverter.ToString(val)
            };
            list.Add((name, s));
        }
        return list;
    }

    static List<Attr> PrinterAttrs()
    {
        var l = new List<Attr>
        {
            Text("attributes-charset", "utf-8"), Text("attributes-natural-language", "en-us"),
            Uri("printer-uri-supported", "http://localhost:631/printers/PDFDirect"),
            Keyword("ipp-versions-supported", "1.1"),
            Keyword("ipp-versions-supported", "1.0"),
            Text("charset-configured", "utf-8"), Text("charset-supported", "utf-8"),
            Text("natural-language-configured", "en-US"), Text("generated-natural-language-supported", "en-US"),
            Text("document-format-default", "application/pdf"),
            Text("document-format-supported", "application/pdf"),
            Text("document-format-supported", "application/postscript"),
            Bool("is-accepting-jobs", true),
            Enum("printer-state", 3), Keyword("printer-state-reasons", "none"),
            Int("queued-job-count", 0),
            Text("printer-info", "PDFSaver Spike IPP"), Text("printer-name", "PDFDirect"),
            Text("printer-make-and-model", "PDFSaver Spike 1.0"),
        };
        l.AddRange(Enums("operations-supported", new[] { 2, 4, 5, 6, 9, 10, 11 }));
        l.AddRange(Enums("media-supported", new[] { 1, 3, 10, 11 })); // Letter/Legal/A4/A5
        l.Add(Enum("media-default", 10));
        l.Add(Enum("media-ready", 10));
        return l;
    }

    static List<Attr> JobAttrs(int id, int state) => new()
    {
        Text("attributes-charset", "utf-8"), Text("attributes-natural-language", "en-us"),
        Uri("job-uri", $"http://localhost:631/jobs/{id}"),
        Int("job-id", id), Enum("job-state", state), Keyword("job-state-reasons", "none"),
    };

    static void Respond(HttpListenerContext ctx, int reqId, List<Attr> attrs, ushort status = 0)
        => RespondStatusWithAttrs(ctx, reqId, status, attrs);

    static void RespondStatus(HttpListenerContext ctx, int reqId, ushort status)
        => RespondStatusWithAttrs(ctx, reqId, status, new List<Attr>());

    static void RespondStatusWithAttrs(HttpListenerContext ctx, int reqId, ushort status, List<Attr> attrs)
    {
        var o = new MemoryStream();
        void W16(ushort v) { o.WriteByte((byte)(v >> 8)); o.WriteByte((byte)v); }
        void W32(int v) { o.WriteByte((byte)(v >> 24)); o.WriteByte((byte)(v >> 16));
            o.WriteByte((byte)(v >> 8)); o.WriteByte((byte)v); }
        o.WriteByte(2); o.WriteByte(0);           // version 2.0
        W16(status); W32(reqId);
        o.WriteByte(0x01);                        // operation-attributes group
        string lastName = "";
        foreach (var at in attrs)
        {
            o.WriteByte(at.Tag);
            // IPP multi-value：同名連續屬性的後續值以 name-length 0 序列化
            var nb = (at.Name == lastName && at.Name.Length > 0)
                ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(at.Name);
            W16((ushort)nb.Length); o.Write(nb);
            W16((ushort)at.Value.Length); o.Write(at.Value);
            lastName = at.Name;
        }
        o.WriteByte(0x03);
        var resp = o.ToArray();
        ctx.Response.ContentType = "application/ipp";
        ctx.Response.ContentLength64 = resp.Length;
        ctx.Response.OutputStream.Write(resp);
        ctx.Response.Close();
        Program.Log($"IPP responded op-status=0x{status:X4} attrs={attrs.Count} bytes={resp.Length}");
    }

    static ushort U16(BinaryReader r) => (ushort)((r.ReadByte() << 8) | r.ReadByte());
    static int I32(BinaryReader r) => I32BE(r.ReadBytes(4));
    static int I32BE(byte[] b) => (b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3];
}
```

- [ ] **Step 2: 建置＋啟動（系統管理員終端機）**

```powershell
dotnet build tools/spikes/SpikeRunner -c Debug
dotnet run --project tools/spikes/SpikeRunner -- ipplist --port 631 --out spike\out\ipp
```
Expected: `IPP listening ...`（若 HttpListener 拒絕 → 保持管理員執行即可）。

- [ ] **Step 3: 安裝 IPP 印表機（人工 GUI，記錄實際路徑）**

設定 → 藍牙與裝置 → 印表機與掃描器 → 新增裝置 → （搜尋失敗後）「我需要的印表機不在清單中」→ 選「使用 IP 地址或主機名稱新增印表機」或「選取共用印表機」路徑中可輸入 URL 的選項，輸入：`http://localhost:631/printers/PDFDirect`；驅動選單選 **Microsoft IPP Class Driver**（若清單出現）。若向導全部拒絕 URL/http（僅收 https 或離線）→ **記錄拒絕訊息原文**（這是 D 的死因判定證據）。
旁路嘗試（記錄結果）：`explorer.exe "printer:http://localhost:631/printers/PDFDirect"`。

- [ ] **Step 4: 觀察協定**

安装成功後：`send --printer PDFDirect --content cjk --pages 2`（印表機名稱以實際為準）。**記錄**：
1. 握手：Get-Printer-Attributes 是否有來訪、驅動是否接受我們的偽裝回應（若中途斷線記 IPP-ERR 前後序）。
2. Print-Job 是否抵達、`magic=%PDF` 與否、`document-format` 屬性值。
3. `%PDF` 抵達時：`inspect --file spike\out\ipp\ippjob-1_*.bin`（副檔名改 .pdf 亦可）→ MediaBox/Count 是否正確反映紙張。
4. spooler 端：`jobs --printer <名稱>` 工作是否順利轉 `Printed`（driver 是否接受我們的 job-state 應答）。

**判定（findings）**：
- `%PDF` 直送且 MediaBox 保真 → **D 成立**：Plan 2 大幅簡化（去 PS/gs/矩陣章節），轉 rev4。
- 收到 `application/postscript` → D 部分成立（免 port monitor 但仍需 gs），記錄並與 A 成本比較後取捨。
- URL 安裝被拒／驅動強制 IPPS／握手失敗無法完成 → **D 死**，主線=A，記錄死因。

- [ ] **Step 5: 清理＋Commit**

解除安裝該印表機（GUI），`teardown` 視需要。

```powershell
git add tools/spikes/SpikeRunner/IppServer.cs
git commit -m "feat(spike): minimal IPP responder for spike D"
git commit -am "test(spike): spike D IPP observations"
```

---

### Task 9: Findings 文件與決策閘

**Files:**
- Create: `docs/superpowers\specs\2026-10-28-spike-findings.md`

- [ ] **Step 1: 撰寫 findings（照模板逐項填入真實觀察值，禁空白）**

```markdown
# Spike Findings（2026-10-28）
機器：Win11 24H2 26100 / 釘選 gs 版號：10.xx（檔名：____）

## A 抓取層
| 項目 | 觀察值 | 判定 |
|---|---|---|
| 3 連發各自成檔（無交錯） | bytes: __/__/__ | PASS/FAIL |
| magic／尾markers（%%EOF/CtrlD 實際組合） | | |
| SNMP on 的工作延遲 | __ s | |
| refused 後 spooler 行為（自動重試間隔／WorkOffline 標誌） | | |
| 重啟 listener 後是否自動送達 | | |
| SetJob RESTART 是否需要／有效 | | |
## B 轉換層
| combo | fixture | exit | bytes | 秒 | MediaBox/mm | 判定 |
|---|---|---|---|---|---|---|
| fitA4 / fitA4autorot / fitLetter / 2stageA4 / gray / noembed / jpeg300 | ... | | | | | |
| CJK TYPE3 | | | | | |
| %%Title 存在與範例值 | | |
| AutoRotatePages 對橫頁實際行為 | | |
## C 管理層
一般權限可用矩陣（jobs/status/restart/cancel exit codes）：
EnableBIDI WMI 屬性：存在/不存在；BIDI 開對 RAW 流影響：
管理層最終結論：WMI（提權期）＋ winspool（一般期），無 PowerShell 子程序。
## D IPP 路線
安裝路徑結果：__；Print-Job magic=__；document-format=__；MediaBox 保真=；
spooler 狀態輪轉=；判定：成立/部分/死（死因原文：__）

## 決策閘（勾選）
[ ] D 成立 → 撰寫 rev4 規格（刪 PS/gs），Plan 2 依 IPP 路線
[ ] D 部分成立 + A PASS → 主線 A（PS+gs），D 記錄為備援
[ ] A PASS（D 死）→ 主線 A：§7.2 依矩陣定案（單階段 fitPage 與否）
[ ] A FAIL 且 LPR fallback 未驗 → 加驗 LPR；LPR 過 → 改 LPR 主線
[ ] 全滅 → 回設計階段（port monitor DLL，原生抓取層）
## 對 rev3 的 Amendment（Plan 2 直接沿用）
1. 印表機 CRUD 實作由「winspool AddPrinter」改為 WMI Win32_TCPIPPrinterPort/Win32_Printer（免 XcvData；僅提權期使用）。
2. StartupRecovery RESTART 步驟存廢依 A 結果：__
3. 紙張/方向/auto 的最終 UI 語意依 B 結果：__
4. %%Title / CJK Type3 / gray 的最終參數依 B 結果：__
```

- [ ] **Step 2: 逐條把 Task 5-8 的記錄粘入，空白處填「未測到＋原因」**

- [ ] **Step 3: Commit＋回報使用者**

```powershell
git add docs/superpowers/specs/2026-10-28-spike-findings.md
git commit -m "docs: spike findings and capture-architecture decision"
```
向使用者回報勾選的決策閘結果，等核准後才撰寫 Plan 2（或 rev4+Plan 2）。
