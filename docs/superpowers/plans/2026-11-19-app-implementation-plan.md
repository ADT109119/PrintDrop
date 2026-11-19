# PDF-Saver 主程式實作計畫（Plan 2 / 純 IPP 2.0 rev4）

**Goal:** 依 [2026-11-19-pdf-saver-design-rev4.md](file:///d:/Project/PDFPrinter/docs/superpowers/specs/2026-11-19-pdf-saver-design-rev4.md) 實作完整、可交付的 `PDFSaver` .NET 9 Windows 應用程式與 xUnit 測試套件，分成兩個里程碑逐步驗證交付。

**Architecture:**
- `src/PDFSaver.Core`（核心引擎）：純 IPP 2.0 `TcpListener`（HTTP/1.1 framing + RFC 8010/8011）、`PdfPig` PDF 驗證與讀頁、SQLite WAL `HistoryStore`、原子命名與輸出服務、僅限歷史紀錄的保留策略、單一消費者 `JobPipeline`、崩潰對帳 `StartupRecovery`，以及 WMI `MSFT_Printer.AddByAdaptivePort` + `winspool.drv` 印表機管理。
- `tests/PDFSaver.Tests`（測試套件）：xUnit 單元測試 + 本機回環 TCP/IPP 端對端整合測試（含 chunked encoding、`100-continue`、3 連發、大小上限、拒絕隔離、失敗重試與崩潰續跑）。
- `src/PDFSaver`（WinForms 應用程式）：系統托盤常駐、歷史紀錄主視窗、Profile／一般設定頁、自我提權安裝 CLI（`--install` / `--repair` / `--uninstall`）、單實例 Mutex + NamedPipe 視窗喚醒。

---

## Milestone 1: `PDFSaver.Core` 核心引擎 + `PDFSaver.Tests` 全套測試

- [x] **Task 1**: 建立 `PDFSaver.sln`、`src/PDFSaver.Core/PDFSaver.Core.csproj` 與 `tests/PDFSaver.Tests/PDFSaver.Tests.csproj`（還原驗證 `Microsoft.Data.Sqlite 9.0.23`、`PdfPig 0.1.16`、`System.Management 9.0.0`、`System.Drawing.Common 9.0.0`、`xunit 2.9.3`）。
- [x] **Task 2**: 實作模型與設定／歷史儲存層（`AppSettings`、`PrintProfile`、`JobModels`、`AppPaths`、`ConfigStore`、`ProfileManager`、`HistoryStore` SQLite WAL）。
- [x] **Task 3**: 實作處理管線元件（`PdfValidator`、`NamingEngine`、`OutputService`、`RetentionService`）。
- [x] **Task 4**: 實作純 IPP 2.0 伺服器（`IppCodec`、`Http11Framing`、`IppListenerService`）。
- [x] **Task 5**: 實作 `JobPipeline`、`StartupRecovery` 與系統整合（`PrinterService`、`AutostartService`、`SingleInstanceGuard`）。
- [x] **Task 6**: 撰寫 `PDFSaver.Tests` 單元與整合測試並達成 `dotnet build` 0 警告 0 錯誤與 `dotnet test` 100% 通過；提交 Milestone 1 並交回 plan review。

---

## Milestone 2: `PDFSaver` WinForms UI + 自我提權安裝程式 + 實機驗收

- [x] **Task 7**: 建立 `src/PDFSaver` WinForms 專案、自我提權安裝引擎（`--install` / `--repair` / `--uninstall` + `%ProgramFiles%\PDFSaver\` 受保護自我複製 + WMI `AddByAdaptivePort` + `PrintDocument` 1 頁自測）。
- [x] **Task 8**: 實作系統托盤圖示、主視窗（歷史清單、搜尋、右鍵選單、失敗改夾重試）、設定視窗（Profile CRUD + 命名即時預覽 + 一般分頁安裝狀態管理）。
- [ ] **Task 9**: 實機安裝測試、真實 Windows 列印端對端驗證、single-file self-contained 發佈（`win-x64` 已發佈驗證 `publish/win-x64/PDFSaver.exe` 與全套測試通過；UAC 提權實機安裝待使用者執行）。
