# 專案架構說明（Project Structure）

本文件記錄 PDF-Saver 專案的目錄與檔案架構，以及各檔案的功能說明。每次新增、編輯或刪除檔案時，請同步更新本文件。

## 根目錄（`D:\Project\PDFPrinter\`）

- `.gitignore`：Git 忽略規則（忽略 `bin/`、`obj/`、`.vs/`、`/tools/vendor/`、`/spike/out/`、`*.user`）。
- `project-structure.md`：整體專案檔案架構與功能說明文件（本檔）。

## 設計與計畫文件（`docs/`）

- `docs/superpowers/specs/2026-10-21-pdf-saver-design.md`：PDF-Saver 設計規格書（rev3，歷史基線），涵蓋早期 PS/Ghostscript 路線設計。
- `docs/superpowers/specs/2026-10-28-spike-findings.md`：Spike A/B/C/D 實測數據紀錄與抓取架構決策閘報告（推薦改採 IPP 2.0 路線並撰寫 rev4 規格）。
- `docs/superpowers/specs/2026-11-19-pdf-saver-design-rev4.md`：PDF-Saver 定案設計規格書（rev4，純 IPP 2.0 架構，免 Ghostscript 與免 `urlacl`）。
- `docs/superpowers/plans/2026-10-28-spike-validation-plan.md`：Spike 驗證計畫（Plan 1），定義 Spike A/B/C/D 的執行步驟、`SpikeRunner` 測試工具實作與決策閘門。
- `docs/superpowers/plans/2026-11-19-app-implementation-plan.md`：PDF-Saver 主程式實作計畫（Plan 2），分成 Milestone 1（Core + Tests）與 Milestone 2（WinForms UI + Installer + 實機驗收）。

## Spike 驗證工具（`tools/spikes/SpikeRunner/`）

- `tools/spikes/SpikeRunner/SpikeRunner.csproj`：.NET 9（`net9.0-windows`）控制台測試工具專案檔，引用 `System.Management` 與 `System.Drawing.Common`。
- `tools/spikes/SpikeRunner/Program.cs`：子命令分派器、參數解析（支援 `--key value` 與布林旗標如 `--landscape`）、路徑環境變數展開與時間戳記日誌輸出。
- `tools/spikes/SpikeRunner/PrinterAdmin.cs`：透過 WMI（`Win32_TCPIPPrinterPort`、`Win32_Printer`、`Win32_PrintJob`）與 `winspool.drv` P/Invoke（`OpenPrinter`、`SetJob`、`ClosePrinter`）進行印表機建刪、佇列查詢、狀態與 `EnableBIDI` 探測及工作控制（`JOB_CONTROL_RESTART` / `JOB_CONTROL_CANCEL`）。
- `tools/spikes/SpikeRunner/Listen.cs`：Spike A 本機回環 TCP RAW Listener（`127.0.0.1`），接收列印串流並分類檔頭魔數（`%PDF`、`%!PS`、`%-PJL`、`Ctrl-D`）與檔尾標記（`%%EOF` / `Ctrl-D`），記錄 `session.log`。
- `tools/spikes/SpikeRunner/Send.cs`：使用 `System.Drawing.Printing.PrintDocument` 送出測試列印工作（支援文字、圖形、CJK 字型、多頁與橫向）。
- `tools/spikes/SpikeRunner/GsMatrix.cs`：Spike B Ghostscript 參數矩陣執行器（測試 `raw`、`fitA4`、`fitA4autorot`、`fitLetter`、`2stageA4`、`gray`、`noembed`、`jpeg300`），支援自動定位 `tools/vendor/gs/` 下的 `gswin64c.exe`、逾時強制終止與 `matrix.csv` 輸出。
- `tools/spikes/SpikeRunner/Inspect.cs`：Spike B PDF/PS 嗅探器（解析 `/MediaBox` 尺寸與頁數、`/Count`、字型類型 `TYPE3`/`TYPE0`/`TTF`/`TYPE1`，以及檢視 `.ps` 檔前導行與 `%%` DSC 標頭）。
- `tools/spikes/SpikeRunner/IppServer.cs`：Spike D 最小 RFC 8010/8011 相容 IPP 測試伺服器（`HttpListener`），支援 `Get-Printer-Attributes`、`Print-Job`、`Create-Job`、`Send-Document`、`Cancel-Job`、`Get-Job-Attributes`、`Get-Jobs`、`Validate-Job`，用於驗證 Microsoft IPP Class Driver 輸出格式與行為。

## Spike 測試樣本（`spike/fixtures/`）

真實 Windows PSCRIPT5 驅動（`MS Publisher Color Printer`）輸出之 `.ps` 樣本與接收日誌（納入 Git 供後續單元／整合測試沿用）：

- `spike/fixtures/spike-a/job-001_114325.ps`：Spike A 三連發第 1 份樣本（2 頁純文字，57,449 B）。
- `spike/fixtures/spike-a/job-002_114325.ps`：Spike A 三連發第 2 份樣本（1 頁 CJK＋圖形，50,740 B）。
- `spike/fixtures/spike-a/job-003_114326.ps`：Spike A 三連發第 3 份樣本（1 頁圖形，34,170 B）。
- `spike/fixtures/spike-a/session.log`：Spike A 三連發 TCP listener 接收日誌。
- `spike/fixtures/spike-b/landscape-text.ps`：Spike B 橫向 1 頁文字樣本（29,054 B）。
- `spike/fixtures/spike-b/cjk100p.ps`：Spike B 100 頁 CJK＋圖形壓力樣本（2,332,642 B）。

## 本地依賴與暫存目錄（不納入 Git）

- `tools/vendor/gs/`（已 `.gitignore`）：Spike 驗證用固定版 Ghostscript（目前含 `gs-10.02.1/bin/gswin64c.exe`、`gsdll64.dll` 與 `VERSION.txt`；正式打包須替換為官方 `10.08.0+`）。
- `spike/out/`（已 `.gitignore`）：Spike 執行期間的暫存輸出、矩陣 PDF 與日誌檔。
