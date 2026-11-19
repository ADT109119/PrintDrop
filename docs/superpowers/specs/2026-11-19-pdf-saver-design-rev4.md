# PDF-Saver 設計規格（Spec）rev 4（純 IPP 2.0 架構）

日期：2026-11-19
狀態：定案架構規格（依 [2026-10-28-spike-findings.md](file:///d:/Project/PDFPrinter/docs/superpowers/specs/2026-10-28-spike-findings.md) 決策閘勾選 Spike D 路線並獲使用者核准取代 rev 3）

> rev3 → rev4 變更摘要：
> 1. **抓取與輸出路線切換為純 IPP 2.0**：採用 Windows 內建 `Microsoft IPP Class Driver` ＋ 應用程式內建 `TcpListener` HTTP/1.1 + IPP 2.0 伺服器（`127.0.0.1:<port>`，預設 `631`），直接接收原生 `%PDF-1.7`（`document-format=application/pdf`）。
> 2. **完全移除 Ghostscript、PSCRIPT5 與 `Standard TCP/IP Port`**：不再依賴 `MS Publisher Color Printer`、`gswin64c.exe`、AGPL 散佈合規文件、`%%Title:` 解析與 Job Object 轉檔看門狗（Spike A/B/C 結果僅保留為歷史備援紀錄）。
> 3. **免 `netsh http add urlacl`**：捨棄 `HttpListener`（`http.sys`），改用 `TcpListener` 實作最小化 HTTP/1.1 framing（支援 `Content-Length`、`Transfer-Encoding: chunked`、`Expect: 100-continue`），可於一般使用者權限直接綁定 `127.0.0.1:<port>`，且邊收邊串流落盤並檢查大小上限與 `%PDF-` 檔頭。
> 4. **PDF 驗證與頁數讀取改用 `PdfPig`（Apache-2.0）**：直接驗證 `%PDF-` 與讀取真實頁數，不額外重編或再壓縮 PDF。
> 5. **結構化中繼資料**：文件名稱（`{doc}`）與送印使用者（`{user}`）直接取自 IPP `Validate-Job` / `Create-Job` 的 `job-name` 與 `requesting-user-name` 屬性。
> 6. **原生真橫向與 CJK 保真**：驅動直接產出真橫向 `MediaBox`（如 `297×210 mm`）與內嵌 `/Subtype /Type0`＋`/CIDFontType2` 中文字型（`Type3=False`），支援 Windows Protected Print Mode（WPP）。
> 7. **安裝與佇列管理修訂**：提權安裝使用 WMI `root\StandardCimv2` 的 `MSFT_Printer.AddByAdaptivePort(IppUrl, Name, ...)`（免 PowerShell 子程序）；強制刪除卡住佇列工作改用 `winspool.drv` `JOB_CONTROL_DELETE = 5`；啟動不再自動送 `SetJob(RESTART)`（Spike D 實測伺服器重啟後 0.65 秒內自動恢復重送）。

---

## 1. 目的與動機

使用者常需把文件「列印成 PDF」，但 Windows 內建的 Microsoft Print to PDF 每次都會跳出「另存新檔」對話框要求手動選路徑。本專案建立一台相容 WPP 的虛擬印表機 `PDF-Saver`，任何應用程式對其列印時，皆會**無對話框**地把驅動產出的原生 PDF 自動存至指定資料夾，並提供：

- 系統托盤常駐與歷史紀錄主視窗（搜尋、過濾、雙擊以系統預設 PDF 程式開啟、右鍵選單與失敗重試）
- 多組可切換 **Profile**（宣告預設紙張、方向、解析度、色彩模式，並定義各自輸出資料夾、命名模板與保留策略）
- 單一檔案發佈、自我提權安裝至 `%ProgramFiles%\PDFSaver\`、完整崩潰恢復與僅限本程式產出檔案之保留修剪

---

## 2. 範圍與約束

| 項目 | 決定 |
|---|---|
| 語言與執行時期 | **C# / .NET 9**（`net9.0-windows`，WinForms UI + Core 程式庫） |
| 使用情境 | 單機、單使用者、有登入桌面 |
| 常駐與權限模型 | **系統托盤常駐 + 開機自啟（HKCU Run，選填）**；主程式全程以**一般權限**執行；僅 `--install / --repair / --uninstall` 以 `runas` 自我重啟提權 |
| 抓取路線 | **純 IPP 2.0**：`Microsoft IPP Class Driver` → `http://localhost:<port>/printers/PDFSaver` → `TcpListener`（HTTP/1.1 + RFC 8010/8011 IPP 2.0）→ 原生 `%PDF-1.7` |
| PDF 驗證引擎 | **`PdfPig`（Apache-2.0）**驗證 PDF 結構並讀取精準頁數（不重編／不執行外部程式） |
| 多 Profile 切換 | **單一印表機 + 托盤快速切換**；Profile 於 IPP `Create-Job`（或 `Print-Job`）接收當下深度快照 |
| 歷史與保留邊界 | 歷史表記錄本程式經手工作（`Saved` / `Failed` / `Cancelled` / `Purged` / `PurgedExternal`）；**保留策略僅修剪本程式 `HistoryIndex` 記錄在案的檔案，絕不掃描或刪除外部檔案** |
| 測試框架 | **xUnit** |

### 明確不做（YAGNI / 範圍外）
- 不引入 Ghostscript、不處理 PostScript / PJL、不負擔 AGPL 授權與原始碼提供義務
- 不做「PDF 產出後再強制等比縮放 / JPEG 降採樣重壓 / 去字型嵌入」（已於決策閘方案 1 確認移除）
- 不做跨使用者 Windows Service、無人值守多用戶、自寫 Kernel/Port Monitor DLL
- 不做內嵌 PDF 預覽與縮圖、不做「每個 Profile 一台印表機」

---

## 3. 架構概觀

```
┌────────────────────────────────────────────────────────────────────────┐
│ PDFSaver.exe（一般權限，Local\ 具名 Mutex 單實例 + NamedPipe 喚醒）       │
│                                                                        │
│ TrayIcon / MainWindow / SettingsForm ── ProfileManager ── ConfigStore  │
│        │                                     (GUID 主鍵)               │
│        ▼                                                               │
│ IppListenerService (TcpListener 127.0.0.1:<port, 預設 631>)            │
│   HTTP/1.1 (Content-Length + chunked + 100-continue)                   │
│   IPP 2.0: Get-Printer-Attributes / Validate-Job / Create-Job /        │
│            Send-Document / Print-Job / Get-Job-Attributes / Cancel-Job │
│   串流接收 → 魔數驗證(%PDF-) → 大小上限檢查 → 寫入 jobs\in\<id>.pdf     │
│        │                                                               │
│        ▼                                                               │
│ JobPipeline（Channel 單一消費者串行處理，狀態機落盤）                    │
│   Received → Validated (PdfPig) → Saved | Failed                       │
│   OutputService (命名引擎 + 原子搬移) → RetentionService → HistoryStore │
│                                                                        │
│ StartupRecovery：啟動時掃描未完成 jobs\in\ 續跑 + 執行保留清理            │
└────────────────────────────────────────────────────────────────────────┘
         ▲ 提權安裝/修復/移除（runas 重啟自身 --install|--repair|--uninstall）
           首次安裝自我複製至 %ProgramFiles%\PDFSaver\ 再於受保護路徑執行
           WMI root\StandardCimv2 MSFT_Printer.AddByAdaptivePort 註冊印表機
```

### 核心元件職責
- **`ConfigStore`**：`%APPDATA%\PDFSaver\settings.json` 與 `profiles\<guid>.json`，原子寫入（`.tmp` → `File.Move(overwrite: true)`），並提供設定匯出／匯入 bundle。
- **`ProfileManager`**：GUID 主鍵 CRUD，確保永遠存在至少一個有效 Profile 與目前預設 Profile，並回傳深層複製（`Clone()`）供工作快照使用。
- **`IppListenerService`**：
  - 僅綁定 `IPAddress.Loopback`（`127.0.0.1`），不依賴 `http.sys`，不需 `netsh http add urlacl`。
  - 回應 Windows 11 `Microsoft IPP Class Driver` 所需全部 21+ 項 IPP 2.0 / Mopria 屬性（含 `printer-uuid`、`printer-device-id`、`document-format-preferred=application/pdf`、`mopria-certified`、`media-*`、`print-color-mode-*`、`printer-resolution-*`）。
  - 依目前作用中 Profile 動態宣告 `media-default`、`media-ready`、`print-color-mode-default`、`printer-resolution-default`、`orientation-requested-default`。
  - **來源與格式驗證**：串流首 5 bytes 必須為 `%PDF-`，否則隔離至 `rejected\` 並記錄警告（不進歷史）；單工作超過 `MaxJobSizeMb`（預設 100 MB）立即中斷並記 `Failed(size-limit)`；零字節視為 `Cancelled`。
  - **逾時控制**：idle 讀寫逾時預設 60 秒、總接收上限預設 600 秒。
- **`JobPipeline` & `PdfValidator`**：
  - `Channel<string>` 串行消費，透過 `PdfPig` 驗證檔案可正常開啟且 `NumberOfPages >= 1`。
  - 成功後呼叫 `OutputService` 展開命名 token 並原子寫入目標資料夾（先寫目標資料夾 `.tmp` 再 `File.Move`），隨後執行該 Profile 的 `RetentionService` 並更新 `HistoryStore` 為 `Saved`、觸發托盤氣球通知。
  - 失敗（PDF 損壞、0 頁、輸出資料夾不存在／無權限、碰撞策略=`fail`）時將暫存檔移至 `failed\<id>.pdf` 並寫入 `Failed` 紀錄，支援從 UI 一鍵重試或改選目標資料夾重試。
- **`HistoryStore`**：SQLite（`PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;`），含 `jobs`、`history`、`seq_counters` 三張表；`{seq}` 每日計數在 `BEGIN IMMEDIATE` 交易內原子遞增，崩潰不重複、不跳號。
- **`RetentionService`**：支援丟進資源回收筒（`SHFileOperationW` `FOF_ALLOWUNDO`）或永久刪除；僅依 `HistoryStore` 已記錄項目修剪，已刪除的 Profile 改走 `settings.json` 全域保留回退（`FallbackRetention`，預設關閉）；另定期清理 `failed\` 超過留存天數或數量上限的暫存檔。
- **`StartupRecovery`**：啟動時檢查 `jobs` 表中處於 `Received` / `Validated` 的未完成工作，對帳 `jobs\in\<id>.pdf` 存在即重新排入 `JobPipeline`，遺失則標記 `Failed`；同時對歷史紀錄進行外部刪除對帳（實體消失者標記 `PurgedExternal`）。

---

## 4. 安裝與提權模型（防提權劫持）

主程式一般權限常駐。設定頁「一般」的安裝／修復／移除以 `Process.Start` 呼叫自身並帶 `--install` / `--repair` / `--uninstall` 與 `Verb = "runas"`。

1. **受保護路徑自我搬移**：提權後先比對目前執行檔路徑是否位於 `%ProgramFiles%\PDFSaver\`；若否，先複製自身至 `%ProgramFiles%\PDFSaver\PDFSaver.exe` 並從該受保護路徑重新啟動執行真正安裝作業，避免使用者目錄遭 DLL/EXE 替換劫持。
2. **印表機註冊（無 PowerShell 子程序）**：
   - 確保程式先於 `%ProgramData%\PDFSaver` 工作區以指定埠啟動 `IppListenerService`（因 Windows `AddByAdaptivePort` 會即時向 `http://localhost:<port>/printers/PDFSaver` 發送 IPP 2.0 `Get-Printer-Attributes` 交握！）。
   - 透過 WMI `\\localhost\root\StandardCimv2` 呼叫 `MSFT_Printer.AddByAdaptivePort(Name = printerName, IppUrl = "http://localhost:<port>/printers/PDFSaver")`。
   - 若印表機已存在或連接埠異常（`Repair` 模式），比對狀態並視需要重建。
3. **開機自啟與自測**：
   - 依設定寫入或移除 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\PDFSaver`（指向 `%ProgramFiles%\PDFSaver\PDFSaver.exe`）。
   - 以 `System.Drawing.Printing.PrintDocument` 送印 1 頁測試頁至新安裝的印表機，等待本機 `IppListenerService` 實收 `%PDF-` 並驗證頁數 ≥ 1 後清理測試輸出，回報成功。
4. **Uninstall**：移除印表機（`Win32_Printer.Delete()`）、移除自啟登錄檔值，預設保留 `%APPDATA%\PDFSaver` 與使用者輸出 PDF。

---

## 5. Profile 模型與 IPP 能力誠實揭露

設定檔路徑：`%APPDATA%\PDFSaver\profiles\<guid>.json`

```json
{
  "id": "b8a1e3f0-5a4c-4c3e-9a1b-2d4f6e8a0c12",
  "name": "A4 標準彩色",
  "ippDefaults": {
    "paperPreset": "A4",
    "orientation": "auto",
    "dpi": 300,
    "colorMode": "color"
  },
  "output": {
    "folder": "C:\\Users\\<user>\\Documents\\PDFSaver"
  },
  "naming": {
    "template": "{yyyy-MM-dd}_{HHmmss}_{seq:000}_{doc}",
    "collision": "append",
    "maxPathChars": 200,
    "sanitize": "strict"
  },
  "retention": {
    "enabled": true,
    "maxFiles": 200,
    "maxAgeDays": 30,
    "mode": "recycle"
  }
}
```

> **語意揭露**：IPP 2.0 模式下，實際頁面版面由來源應用程式與 Windows `Microsoft IPP Class Driver` 依列印對話框與驅動查詢到的 `Get-Printer-Attributes` 決定（例如橫向列印會直接產出真橫向 `MediaBox`）。Windows 可能會短暫快取印表機預設屬性；若在來源端明確選取不同紙張或色彩，會以列印工作送出的選擇為主。切換 Profile 會立即影響之後所有新進入 `Create-Job` 的工作。

---

## 6. 命名、保留與敏感檔案治理

- **命名 Token**：`{yyyy} {MM} {dd} {HH} {mm} {ss}`、`{datetime}`、`{seq}` / `{seq:000}`（每日於 SQLite `BEGIN IMMEDIATE` 遞增）、`{doc}`（IPP `job-name`，無則 `Job-<id>`）、`{user}`（IPP `requesting-user-name`）、`{profile}`、`{pages}`（`PdfPig` 實讀輸出頁數）、`{n}`（碰撞後綴）。模板留空預設 `{yyyy-MM-dd}_{HHmmss}_{seq:000}`。
- **嚴格路徑淨化**：取代 Windows 非法字元、去除結尾點與空白、避開裝置保留字（`CON`、`PRN`、`AUX`、`NUL`、`COM1`–`COM9`、`LPT1`–`LPT9`）、按 `maxPathChars` 裁切檔名主體並保留 `.pdf` 與 `{n}`。
- **保留策略與 `failed\` 治理**：
  - 成功寫入後與程式啟動時自動依 Profile（或已刪除 Profile 的全域回退規則）修剪超出 `maxFiles` 或 `maxAgeDays` 的歷史紀錄與實體 PDF。
  - `failed\*.pdf` 為**未加密**之原始列印 PDF，預設保留 30 天、上限 500 檔；設定頁提供明確敏感內容提醒與「立即清除失敗留存」按鈕。

---

## 7. 目錄佈局

```text
%ProgramFiles%\PDFSaver\         # 提權安裝位置（防提權劫持）
   PDFSaver.exe                  # .NET 9 single-file self-contained exe
%ProgramData%\PDFSaver\          # 系統工作區（固定 ASCII 路徑）
   jobs\in\<id>.pdf              # 接收中與待入庫佇列
   failed\<id>.pdf               # 失敗留存（含未加密文件內容，受治理限制）
   rejected\<id>.bin             # 非 %PDF- 隔離樣本（只記 log，不進歷史）
   logs\                         # 滾動執行日誌
%APPDATA%\PDFSaver\              # 使用者設定與資料庫
   settings.json
   profiles\<guid>.json
   history.db                    # SQLite WAL（history / jobs / seq_counters）
<各 Profile 指定之輸出資料夾>
```

---

## 8. 歷史視窗與系統托盤 UI

- **系統托盤（NotifyIcon）**：左鍵雙擊開啟歷史視窗；右鍵選單提供快速切換目前 Profile（勾選顯示）、開啟目前輸出資料夾、暫停／恢復提示、開啟歷史視窗、開啟設定頁、結束程式（確認後關閉）。
- **主視窗（歷史清單）**：清單欄位含 **名稱 · 時間 · 大小 · 頁數 · 來源文件 · Profile · 狀態**；支援關鍵字過濾、狀態篩選、重新整理（自動對帳外部刪除）、開啟輸出資料夾、快速切換 Profile、開啟設定頁。
  - 雙擊項目以系統預設 PDF 檢視器開啟；右鍵支援開啟、開啟所在資料夾、複製完整路徑、於檔案總管反白選取、刪除（從清單移除並可選刪檔）、失敗項目重試（含資料夾無效時改選路徑重試）。
- **設定頁（分頁設計）**：
  - **Profile 分頁**：新增／複製／刪除／設為預設、編輯 IPP 預設值、輸出資料夾瀏覽、命名模板即時預覽、保留策略（選永久刪除時顯示確認提示）。
  - **一般分頁**：開機自啟、IPP 監聽埠號（預設 `631`）、印表機名稱（預設 `PDF-Saver`）、失敗留存天數與立即清除（附未加密提醒）、安裝狀態檢測與提權安裝／修復／移除按鈕、設定匯出／匯入與重設。
