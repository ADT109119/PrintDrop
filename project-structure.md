# 專案架構說明（Project Structure）

本文件記錄 PrintDrop（原開發代號 `PDF-Saver`）專案的目錄與檔案架構，以及各檔案的功能說明。每次新增、編輯或刪除檔案時，請同步更新本文件。

## 根目錄（`D:\Project\PDFPrinter\`）

- `.gitignore`：Git 忽略規則（忽略 `bin/`、`obj/`、`.vs/`、`/tools/vendor/`、`/spike/out/`、`/publish/`、`*.user`）。
- `LICENSE`：MIT License 授權條款檔。
- `PDFSaver.sln`：PrintDrop 正式 .NET 9 解決方案檔（包含 `PDFSaver.Core`、`PDFSaver` 與 `PDFSaver.Tests`）。
- `README.md`：PrintDrop 完整使用說明書（含 Banner／ICON／Badges、功能亮點、4 張實機截圖、快速安裝、快捷鍵對照、命名 Token、安全揭露與建置發佈指令）。
- `project-structure.md`：整體專案檔案架構與功能說明文件（本檔）。

## CI/CD 與自動化發佈（`.github/`）

- `.github/workflows/release.yml`：GitHub Actions 自動發佈工作流程，於推送 `v*` Tag（如 `v1.1.0`）後在 `windows-latest` 自動執行 `Release` 測試套件，建置並壓縮 **Standard 獨立單檔版** 與 **ReadyToRun AOT 預先編譯單檔版**（`.exe` 與含 `README.md`／`LICENSE` 之 `.zip`）及 `SHA256SUMS.txt`，並自動建立對應 GitHub Release。

## 設計與計畫文件（`docs/`）

- `docs/images/icon.png`：README 使用之 `PrintDrop` 應用程式方形圖示（`512×512`）。
- `docs/images/banner.png`：README 頁首使用之 `PrintDrop` 橫幅 Banner（`1376×548`）。
- `docs/images/history-window.png`：README 使用之列印歷史紀錄主視窗截圖。
- `docs/images/settings-profile.png`：README 使用之 Profile 設定（Custom 尺寸與 X/Y 偏移）截圖。
- `docs/images/settings-general.png`：README 使用之一般設定與 UAC 印表機安裝精靈截圖。
- `docs/images/quick-preview.jpg`：README 使用之內建 Quick Look PDF 瀏覽器截圖。
- `docs/superpowers/specs/2026-10-21-pdf-saver-design.md`：PDF-Saver 設計規格書（rev3，歷史基線），涵蓋早期 PS/Ghostscript 路線設計。
- `docs/superpowers/specs/2026-10-28-spike-findings.md`：Spike A/B/C/D 實測數據紀錄與抓取架構決策閘報告（推薦改採 IPP 2.0 路線並撰寫 rev4 規格）。
- `docs/superpowers/specs/2026-11-19-pdf-saver-design-rev4.md`：PrintDrop / PDF-Saver 定案設計規格書（rev4，純 IPP 2.0 架構，免 Ghostscript 與免 `urlacl`）。
- `docs/superpowers/plans/2026-10-28-spike-validation-plan.md`：Spike 驗證計畫（Plan 1），定義 Spike A/B/C/D 的執行步驟、`SpikeRunner` 測試工具實作與決策閘門。
- `docs/superpowers/plans/2026-11-19-app-implementation-plan.md`：PrintDrop / PDF-Saver 主程式實作計畫（Plan 2），分成 Milestone 1（Core + Tests）與 Milestone 2（WinForms UI + Installer + 實機驗收）。

## 桌面應用程式（`src/PDFSaver/`）

- `src/PDFSaver/PDFSaver.csproj`：.NET 9（`net9.0-windows10.0.22000.0`）WinForms 應用程式專案檔（`WinExe`、`AssemblyName` 為 `PrintDrop`、版本 `1.2.0`、`ApplicationIcon` 指定為 `Resources\PrintDrop.ico`、PerMonitorV2 高 DPI、內嵌透明去背 `app-icon.png` 與 `PrintDrop.ico` 資源、啟用 Windows 原生 `Windows.Data.Pdf` WinRT 預覽支援、引用 `PDFSaver.Core`）。
- `src/PDFSaver/Resources/app-icon.png`：從品牌主視覺精修去背之透明圓角 `PrintDrop` PNG 圖示（`512×512`，用於關於分頁、執行期警告圖示與 `.ico` 產生）。
- `src/PDFSaver/Resources/PrintDrop.ico`：多解析度 Windows 應用程式圖示（`16`–`256px`），同時用於 `.exe` PE 資源、工作列、視窗標題列與系統托盤。
- `src/PDFSaver/Program.cs`：`[STAThread]` 進入點，分派提權安裝動詞（`--install` / `--repair` / `--uninstall`）、單實例檢查與喚醒，以及托盤常駐啟動。
- `src/PDFSaver/Services/AppLogger.cs`：寫入 `%ProgramData%\PrintDrop\logs\printdrop-yyyy-MM-dd.log` 的執行緒安全每日滾動日誌器（保留 14 天）。
- `src/PDFSaver/Services/InstallerCli.cs`：單檔自我提權安裝／修復／移除引擎（複製至受保護 `%ProgramFiles%\PrintDrop\PrintDrop.exe`、啟動暫時 IPP 監聽並以 `MSFT_Printer.AddByAdaptivePort` 註冊、執行 1 頁列印自測；支援 `--endpoint` 單台操作與 `--manifest` 單次 UAC 批次多印表機安裝／修復／移除）。
- `src/PDFSaver/Services/AppRuntime.cs`：組合並管理 `ProfileManager`、`HistoryStore`、`JobPipeline`、`StartupRecovery` 與 `IppListenerService` 生命週期與錯誤狀態（支援測試用可選 `pathsOverride`）。
- `src/PDFSaver/Services/PdfPreviewRenderer.cs`：基於 Windows 原生 `Windows.Data.Pdf`（Direct2D）的執行緒安全、免檔案鎖定 PDF 分頁渲染器，支援高 DPI 縮放渲染與旋轉檢視。
- `src/PDFSaver/UI/AppIcons.cs`：由內嵌 `PrintDrop.app.ico` 與去背 `PrintDrop.icon.png` 載入高解析系統托盤與視窗圖示（支援正常／橘色驚嘆號警告疊加狀態）。
- `src/PDFSaver/UI/TrayApplicationContext.cs`：系統托盤常駐控制、右鍵切換 Profile、可點擊氣球通知、設定視窗關閉／重開生命週期與安全結束清理。
- `src/PDFSaver/UI/MainWindow.cs`：歷史紀錄主視窗（雙緩衝清單含來源印表機欄位、自動換行搜尋與狀態過濾列、空白鍵／雙擊 Quick Look 內建預覽與清單選取即時跟隨、右鍵系統開啟與失敗改選資料夾重試）。
- `src/PDFSaver/UI/PdfPreviewForm.cs`：內建 Quick Look PDF 瀏覽器視窗（空白鍵／`Esc` 秒關、縮小／放大／自訂倍率、符合寬度／符合整頁、`Ctrl+滾輪` 縮放、左鍵拖曳平移、頁碼跳轉、旋轉 90° 與系統開啟／資料夾定位）。
- `src/PDFSaver/UI/SettingsForm.cs`：四分頁設定視窗（`Profile 設定` 含 CRUD／Custom 紙張寬高與 1:1／等比縮放模式及 X/Y 位置偏移／即時命名預覽含 `{printer}`／永久刪除確認與「永不自動刪除實體檔案」開關；`印表機管理` 含多台虛擬印表機 CRUD／個別綁定 Profile 或跟隨作用中 Profile／獨立 IPP 端點檢視／Windows 安裝狀態與單台或批次 UAC 安裝修復移除與測試頁；`一般設定` 含自啟、埠號、失敗留存清除、全域回退「永不自動刪除實體檔案」開關與設定匯出匯入；`關於` 分頁含版本與 Pure IPP 2.0 架構資訊、本機設定／日誌目錄快速開啟、Quick Look 快捷鍵速查、開源致謝與 MIT 授權條款，採自適應版面避免文字遮擋）。

## 核心程式庫（`src/PDFSaver.Core/`）

- `src/PDFSaver.Core/PDFSaver.Core.csproj`：.NET 9（`net9.0-windows`）核心程式庫專案，引用 `Microsoft.Data.Sqlite`、`PdfPig`、`System.Management` 與 `System.Drawing.Common`。
- `src/PDFSaver.Core/Models/AppSettings.cs`：全域應用程式設定、多台虛擬印表機設定模型（`VirtualPrinterConfig` 含 `Id`/`Name`/`Uuid`/`EndpointPath`/`ProfileId`）與匯出／匯入設定包模型（`AppSettings`、`SettingsBundle`）。
- `src/PDFSaver.Core/Models/PrintProfile.cs`：GUID 主鍵 Profile 模型（`PrintProfile`、`IppDefaults` 含 `CustomWidthMm`/`CustomHeightMm`、`PageLayoutOptions` 含 `ResizeMode` 與 `OffsetXMm`/`OffsetYMm`、`OutputOptions`、`NamingOptions`、`RetentionOptions` 含 `KeepPhysicalFiles`）與 PWG 紙張預設對應表（`PaperPresets`）。
- `src/PDFSaver.Core/Models/JobModels.cs`：列印工作狀態機列舉（`JobStatus`）、IPP 工作屬性中繼資料（`IppJobMetadata`）、`JobRecord`（含 `PrinterName`）、`HistoryEntry`（含 `PrinterName`）與 `PdfValidationResult`。
- `src/PDFSaver.Core/Storage/AppPaths.cs`：解析使用者設定目錄（`%APPDATA%\PrintDrop`，含舊版 `PDFSaver` 首次自動遷移）、系統工作區（`%ProgramData%\PrintDrop`）與受保護安裝目錄（`%ProgramFiles%\PrintDrop`）。
- `src/PDFSaver.Core/Storage/ConfigStore.cs`：崩潰安全（`.tmp` 原子替換）之 `settings.json`、`profiles\<guid>.json` 與匯出／匯入 bundle 讀寫服務。
- `src/PDFSaver.Core/Storage/ProfileManager.cs`：執行緒安全之 Profile GUID CRUD、多台虛擬印表機 CRUD（含舊版單印表機設定自動遷移、名稱重複與字元檢查、端點路徑解析與個別 Profile 綁定／刪除回退）、預設值初始化、深層快照與設定更新通知。
- `src/PDFSaver.Core/Storage/HistoryStore.cs`：SQLite WAL 資料庫（`jobs`、`history`、`seq_counters`，含舊版資料庫自動補齊 `printer_name` 欄位遷移），支援 `BEGIN IMMEDIATE` 每日流水號遞增、含印表機名稱之歷史查詢、狀態更新與外部刪除對帳（`PurgedExternal`）。
- `src/PDFSaver.Core/Processing/PdfValidator.cs`：檢驗 `%PDF-` 檔頭並使用 `PdfPig` 驗證結構與讀取精準頁數。
- `src/PDFSaver.Core/Processing/PdfGeometryService.cs`：以 `PdfPig` 進行無損（向量／字型保留）PDF 頁面幾何後處理，支援 `Custom` 紙張大小、`1:1 原比例`／`等比縮放貼合` 模式、頁面旋轉正規化與 `X/Y`（mm）平移偏移。
- `src/PDFSaver.Core/Processing/NamingEngine.cs`：展開命名 token（含 `{yyyy-MM-dd}`、`{HHmmss}`、`{seq:000}`、`{doc}`、`{user}`、`{profile}`、`{printer}`、`{pages}`、`{n}`）、嚴格 Windows 檔名淨化、保留裝置名稱防護與 `maxPathChars` 裁切。
- `src/PDFSaver.Core/Processing/OutputService.cs`：於寫入前視 Profile 需求套用 `PdfGeometryService` 尺寸／偏移轉換，並處理檔名碰撞策略（`append` / `overwrite` / `fail`）與跨磁碟區原子寫入目標資料夾。
- `src/PDFSaver.Core/Processing/RetentionService.cs`：僅針對 `HistoryStore` 在案檔案執行保留修剪（資源回收筒 `SHFileOperationW`、永久刪除或僅修剪歷史狀態並保留實體檔 `KeepPhysicalFiles`）、已刪 Profile 全域回退修剪與 `failed\` 暫存檔清理。
- `src/PDFSaver.Core/Ipp/IppCodec.cs`：RFC 8010/8011 二進位編解碼器與 Windows 11 IPP Class Driver / Mopria 印表機屬性建構器（含 PWG `custom_min`／`custom_max` 與動態自訂紙張關鍵字宣告）。
- `src/PDFSaver.Core/Ipp/Http11Framing.cs`：基於 `NetworkStream` 的低記憶體 HTTP/1.1 framing（支援 `Content-Length`、`Transfer-Encoding: chunked`、`Expect: 100-continue` 與大小上限即時中斷）。
- `src/PDFSaver.Core/Ipp/IppListenerService.cs`：本機回環 `TcpListener` IPP 2.0 伺服器（免 `urlacl`），依請求端點路徑（`/printers/<endpoint>`）路由多台虛擬印表機並回應各別 UUID／名稱／綁定 Profile 屬性、串流接收原生 PDF、隔離非 PDF 至 `rejected\`、記錄超大失敗與派送工作至管線。
- `src/PDFSaver.Core/Pipeline/JobPipeline.cs`：單一消費者 `Channel` 串行處理管線（`Received → Validated → Saved | Failed`），支援失敗改選資料夾重試。
- `src/PDFSaver.Core/Pipeline/StartupRecovery.cs`：啟動時對帳未完成暫存工作續跑、外部刪除對帳與保留／失敗清理。
- `src/PDFSaver.Core/SystemIntegration/PrinterService.cs`：使用 WMI `root\StandardCimv2` `MSFT_Printer.AddByAdaptivePort` 安裝 IPP 印表機，及 `Win32_Printer`（含批次 `GetAllInstalledPrinters`）／`Win32_PrintJob`／`winspool.drv`（`JOB_CONTROL_RESTART=4`、`JOB_CONTROL_DELETE=5`）佇列讀控與 1 頁列印自測。
- `src/PDFSaver.Core/SystemIntegration/AutostartService.cs`：`HKCU\...\Run` 開機自啟登錄檔管理（鍵名 `PrintDrop` 並自動清理舊 `PDFSaver` 鍵）。
- `src/PDFSaver.Core/SystemIntegration/SingleInstanceGuard.cs`：`Local\PrintDrop.SingleInstance` Mutex 單實例保護與 NamedPipe 視窗喚醒機制。

## 測試套件（`tests/PDFSaver.Tests/`）

- `tests/PDFSaver.Tests/PDFSaver.Tests.csproj`：xUnit 測試專案檔（`net9.0-windows10.0.22000.0`，啟用 `UseWindowsForms` 並引用 `PDFSaver.Core` 與 `PDFSaver`）。
- `tests/PDFSaver.Tests/Helpers/TestPdfFactory.cs`：產生可被 `PdfPig` 解析之合法多頁 PDF 測試資料與隔離暫存測試環境 `TempTestScope`。
- `tests/PDFSaver.Tests/NamingEngineTests.cs`：命名 token（含 `{printer}`）展開、空模板回退、Windows 非法字元／保留名稱淨化、路徑長度裁切與預覽測試。
- `tests/PDFSaver.Tests/ProfileAndConfigTests.cs`：Profile GUID CRUD、多台虛擬印表機 CRUD／舊版遷移／Profile 綁定與刪除回退、深層快照隔離、末筆刪除保護與設定匯出／匯入往返測試。
- `tests/PDFSaver.Tests/HistoryStoreTests.cs`：SQLite WAL 模式驗證、舊版資料表自動補齊 `printer_name` 遷移、併發 `NextSequence` 連續性、含印表機名稱之歷史搜尋過濾與外部刪除對帳測試。
- `tests/PDFSaver.Tests/PdfValidatorAndOutputTests.cs`：有效／空檔／損壞／非 PDF 驗證與 `append`／`overwrite`／`fail`／缺失資料夾寫入測試。
- `tests/PDFSaver.Tests/PdfGeometryServiceTests.cs`：`Custom` 紙張 `1:1 原比例`／`等比縮放貼合` 模式、頁面旋轉正規化、`X/Y` 平移座標驗證與 `OutputService` 零修改直通／轉換整合測試。
- `tests/PDFSaver.Tests/PdfPreviewTests.cs`：`PdfPreviewRenderer` 多頁渲染／縮放／旋轉／無檔案鎖定測試、`PdfPreviewForm` 工具列不溢出與縮放導覽測試，以及 `MainWindow` 空白鍵開關與選取即時連動測試。
- `tests/PDFSaver.Tests/RetentionServiceTests.cs`：數量／天數保留修剪、絕不觸碰外部未記錄檔案驗證、`KeepPhysicalFiles` 僅更新歷史狀態不刪實體檔、已刪 Profile 全域回退與 `failed\` 清理測試。
- `tests/PDFSaver.Tests/IppCodecAndHttpFramingTests.cs`：IPP 多屬性編解碼、標準／`Custom` Profile 動態反映至 IPP 屬性、HTTP chunked 解碼與大小上限強制中斷測試。
- `tests/PDFSaver.Tests/PipelineIntegrationTests.cs`：本機回環真實 IPP 端對端整合測試（標準、多印表機端點路由＋個別綁定 Profile＋`{printer}` 命名展開、chunked + `100-continue`、三連發、`Custom` 尺寸＋偏移存檔、非 PDF 隔離、大小超限、缺夾失敗與改夾重試、當機恢復）。
- `tests/PDFSaver.Tests/UiLayoutAndLifecycleTests.cs`：STA WinForms UI 回歸測試（驗證 `SettingsForm` 全四分頁所有按鈕／核取方塊／標籤未裁切且不超出捲動視埠、`印表機管理` 分頁清單與 Profile 綁定顯示、`MainWindow` 印表機欄位、`關於` 分頁版本／目錄／MIT 授權／內嵌圖示與群組邊界檢查、透明圖示與 `AppIcons` 載入檢查、`Custom` 切換啟用行為，以及托盤非強制與主視窗強制路徑關閉後皆可重新開啟）。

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
- `publish/`（已 `.gitignore`）：`dotnet publish` 單一執行檔輸出目錄（如 `publish/win-x64/PrintDrop.exe`）。
