

<p align="center">
  <img src="docs/images/icon.png" alt="PrintDrop Icon" width="96" />
</p>

<h1 align="center">PrintDrop</h1>

<p align="center">
  <strong>一印即存、免「另存新檔」對話框的 Windows 原生 IPP 2.0 虛擬 PDF 印表機工具</strong>（原開發代號：<code>PDF-Saver</code>）
</p>

<p align="center">
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-1676D2.svg" alt="License: MIT" /></a>
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20(x64)-0078D4?logo=windows&logoColor=white" alt="Platform: Windows 10/11 x64" />
  <img src="https://img.shields.io/badge/.NET-9.0-512BD4?logo=dotnet&logoColor=white" alt=".NET 9.0" />
  <img src="https://img.shields.io/badge/Protocol-IPP%202.0%20Native-185A9D" alt="IPP 2.0 Native" />
  <img src="https://img.shields.io/badge/Windows%20Protected%20Print-Compatible-0A7E66" alt="WPP Compatible" />
  <img src="https://img.shields.io/badge/Tests-50%20Passed%20(xUnit)-2EA44F" alt="Tests: 50 Passed" />
</p>

<p align="center">
  <img src="docs/images/banner.png" alt="PrintDrop — Zero-Dialog Windows IPP 2.0 PDF Printer" width="100%" />
</p>

Windows 內建的 Microsoft Print to PDF 每次列印都會跳出「另存新檔」視窗要求手動選路徑。**PrintDrop** 的設計初衷就是徹底省去這個打斷流程的步驟：在任何應用程式對「`PrintDrop`」列印時，程式會直接透過本機 IPP 2.0 接收原生 `%PDF-1.7` 輸出，依您選用的 Profile 自動命名並寫入指定資料夾，同時提供多組 Profile 切換、**Custom 自訂尺寸／列印位置偏移校正**，以及 **空白鍵秒開的內建 Quick Look PDF 瀏覽器**。

---

## 目錄

- [核心特色](#核心特色)
- [介面預覽](#介面預覽)
- [系統需求與安裝指南](#系統需求與安裝指南)
- [功能與操作說明](#功能與操作說明)
- [命名模板 Token 與路徑規則](#命名模板-token-與路徑規則)
- [目錄與資料存放位置](#目錄與資料存放位置)
- [架構概觀（rev4 純 IPP 2.0）](#架構概觀rev4-純-ipp-20)
- [已知語意與安全揭露](#已知語意與安全揭露)
- [開發、測試與發佈](#開發測試與發佈)
- [授權條款](#授權條款)

---

## 核心特色

- **純 IPP 2.0 原生列印抓取（相容 Windows Protected Print Mode）**
  - 使用 Windows 內建 `Microsoft IPP Class Driver` 搭配應用程式內建本機 loopback `TcpListener` HTTP/1.1 + IPP 2.0 伺服器（預設 `127.0.0.1:631`），直接取得向量字型完整、真橫向版面的 `%PDF-1.7` 檔案。
  - **零 Ghostscript、零 AGPL 授權負擔、免 `netsh http add urlacl`、免系統管理員常駐**（主程式全程以一般使用者權限執行，僅在安裝／修復／移除印表機時透過 UAC 提權）。
- **多台虛擬印表機名稱管理（吃印表機名稱的舊軟體救星）**
  - 單一 IPP 監聽埠即可同時管理多台 Windows 虛擬印表機（各自擁有獨立 IPP 端點路徑 `/printers/...` 與 UUID），可於「**設定 → 印表機管理**」新增、複製、刪除與批次安裝／修復／移除。
  - 每台印表機可選擇**綁定專屬 Profile**（獨立紙張、偏移、輸出資料夾與命名模板）或保持「跟隨目前使用中的 Profile」，並支援 `{printer}` 命名 Token 與歷史清單印表機欄位搜尋。
- **多組可切換 Profile（托盤／主視窗同步切換）**
  - 支援預設紙張（`A4`、`Letter`、`Legal`、`A5`、`A3`、`B5`、`Custom`）、方向、DPI、色彩模式、各自獨立的輸出資料夾、命名模板與保留策略。
- **Custom 自訂紙張與列印位置偏移（X / Y 校正）**
  - 支援手動輸入自訂尺寸（`10.0`–`5000.0 mm`），並可針對不同工作流切換「**1:1 原比例對位**（不縮放，適合支票／標籤套表）」或「**等比縮放貼合目標尺寸**」。
  - 提供**水平 X（+右 / -左）** 與 **垂直 Y（+下 / -上）**（單位：`mm`）座標偏移，無論選擇標準紙張或 `Custom` 皆可套用，並保留原始向量文字與內嵌字型（透過 `PdfPig` 無損幾何轉換）。
- **內建 Quick Look PDF 瀏覽器（空白鍵秒開／縮放／旋轉）**
  - 採用 Windows 原生 `Windows.Data.Pdf`（Direct2D）渲染，預覽期間不鎖定磁碟 PDF 檔案。
  - 在歷史清單按 **空白鍵** 或 **雙擊** 立即開啟預覽、再按空白鍵或 `Esc` 秒關；預覽開啟時可用上下方向鍵切換清單項目即時預覽下一份文件。
  - 內建完整工具列與快捷鍵：放大／縮小／倍率輸入（`20%`–`500%`）、`Ctrl + 滾輪` 以游標為中心縮放、符合寬度／符合整頁、滑鼠左鍵拖曳平移、頁碼跳轉與 90° 旋轉檢視。
- **崩潰恢復與安全保留清理**
  - SQLite WAL 狀態機搭配 `BEGIN IMMEDIATE` 每日原子流水號，程式或電腦異常中斷重啟後自動接續處理佇列，不重複、不漏號。
  - 保留策略（丟進資源回收筒或永久刪除）**嚴格僅針對本程式歷史紀錄在案的檔案**執行修剪，絕不掃描或誤刪資料夾內其他外部檔案。

---

## 介面預覽

> 註：以下實機截圖拍攝於更名為 `PrintDrop` 前之 `PDF-Saver` 時期，界面操作邏輯與新版完全一致。

### 1. 列印歷史紀錄主視窗
即時顯示本機 IPP 監聽狀態、目前作用中 Profile、搜尋與狀態篩選列，以及清單雙擊／空白鍵預覽提示。

![列印歷史紀錄主視窗](docs/images/history-window.png)

### 2. Profile 設定（自訂紙張尺寸、縮放模式與位置偏移）
支援多組 Profile CRUD、自訂紙張寬高（mm）、1:1 原比例／等比縮放模式、水平 X / 垂直 Y 偏移（mm）、即時檔名預覽與個別保留策略。

![Profile 設定與自訂尺寸偏移](docs/images/settings-profile.png)

### 3. 一般設定與 UAC 虛擬印表機安裝精靈
可管理開機自動啟動、托盤氣球通知、本機監聽埠號、失敗 PDF 留存上限與敏感內容清除、全域回退規則，以及一鍵安裝／修復／移除印表機與送出測試頁。

![一般設定與虛擬印表機安裝](docs/images/settings-general.png)

### 4. 內建 Quick Look PDF 預覽視窗
空白鍵即開即關，支援縮放倍率切換、`Ctrl + 滾輪` 縮放、符合寬度／符合整頁、拖曳平移、換頁與 90° 旋轉檢視，底部顯示實際頁面尺寸（mm）。

![內建 Quick Look PDF 預覽視窗](docs/images/quick-preview.jpg)

---

## 系統需求與安裝指南

### 系統需求
- **作業系統**：Windows 10 / Windows 11（x64，需具備 Windows 內建 `Microsoft IPP Class Driver`）
- **執行環境**：發佈後的單一執行檔 `PrintDrop.exe` 已內含 .NET 9 Runtime，**免額外安裝 .NET 執行環境或任何第三方瀏覽器／Ghostscript**

### 首次安裝步驟
1. 下載或編譯取得 `PrintDrop.exe`（位於 `publish\win-x64\PrintDrop.exe`），直接雙擊執行（亦可加 `--tray` 參數於背景托盤啟動）。
2. 在系統托盤圖示點右鍵（或於歷史視窗工具列點擊「**設定**」）開啟「**設定 → 印表機管理**」。
3. 確認或新增所需的虛擬印表機名稱（預設 `PrintDrop`，可依軟體需求建立多台並綁定專屬 Profile），點擊「**安裝此印表機**」或「**安裝全部未安裝**」。
4. 同意 UAC 提權後，安裝精靈會自動：
   - 將執行檔自我複製至受保護路徑 `%ProgramFiles%\PrintDrop\PrintDrop.exe`（防止低權限路徑替換劫持）。
   - 啟動暫時 IPP 監聽並透過 WMI `MSFT_Printer.AddByAdaptivePort` 註冊 `Microsoft IPP Class Driver` 虛擬印表機。
   - 自動送出 1 頁列印自測並驗證本機收檔頁數 ≥ 1。
5. 安裝完成後，從記事本、Office、瀏覽器或任何 Windows 軟體點擊列印並選擇 `PrintDrop`，PDF 便會靜默自動存入目前作用中 Profile 的資料夾。

### 支援的命令列參數
- `PrintDrop.exe`：以一般權限啟動（若已在執行中則透過 NamedPipe 喚醒既有主視窗）
- `PrintDrop.exe --tray`：啟動並常駐於系統托盤（不主動彈出歷史視窗；HKCU 開機自啟預設使用此旗標）
- `PrintDrop.exe --install` / `--repair` / `--uninstall`：提權安裝、修復或移除虛擬印表機（亦可帶 `--port`、`--printer`、`--uuid`、`--endpoint` 或 `--manifest` 批次安裝）

> **從舊版 `PDF-Saver` 升級說明**：新版 `PrintDrop` 首次於一般環境啟動時，若偵測到 `%APPDATA%\PrintDrop` 尚未建立且舊有 `%APPDATA%\PDFSaver` 存在，會自動複製既有設定檔、Profile 與歷史資料庫至 `%APPDATA%\PrintDrop`。若原本已安裝過名為 `PDF-Saver` 的印表機，可於「設定 → 一般與安裝」維持使用或改名為 `PrintDrop` 後重新點擊「安裝印表機」。

---

## 功能與操作說明

### 主視窗與系統托盤
- **系統托盤右鍵選單**：可快速切換作用中 Profile、開啟目前輸出資料夾、重新啟動 IPP 監聽、開啟設定或結束 `PrintDrop`。
- **可點擊氣球通知**：每當列印成功會彈出檔名與頁數通知，點擊氣球可直接以預設軟體開啟該 PDF；失敗時點擊可帶出歷史視窗。
- **歷史清單管理**：支援關鍵字搜尋（檔名、來源文件、印表機、Profile、路徑）與狀態篩選（`Saved`、`Failed`、`Cancelled`、`Purged`、`PurgedExternal`）；失敗項目支援原夾重試或「**改選資料夾重試...**」；刪除紀錄時可選僅移除紀錄或連同 PDF 移至資源回收筒。
- **設定與關於分頁**：於「設定」視窗提供 `Profile 設定`、`印表機管理`、`一般設定` 與 `關於` 四個分頁，可從「關於」分頁檢視程式版本、快速開啟本機設定與日誌目錄、查閱快捷鍵速查、開源元件致謝與完整 MIT 授權條款。

### 內建瀏覽器快捷鍵一覽

| 操作區域 | 按鍵 / 滑鼠操作 | 功能 |
|---|---|---|
| **歷史紀錄清單** | `Space`（空白鍵） | 開啟 / 關閉 Quick Look 內建預覽 |
| **歷史紀錄清單** | `雙擊項目` | 於內建瀏覽器開啟並聚焦該 PDF |
| **歷史紀錄清單** | `↑` / `↓`（預覽開啟中） | 不離開清單即時切換預覽上／下一份列印件 |
| **預覽視窗** | `Space` / `Esc` | 立即關閉預覽並將焦點返回清單 |
| **預覽視窗** | `Ctrl + 滑鼠滾輪` | 以游標位置為中心平滑放大 / 縮小 |
| **預覽視窗** | `+` / `-` / `0`（有無 `Ctrl` 皆可） | 放大（×1.25）/ 縮小（÷1.25）/ 恢復 100% |
| **預覽視窗** | `W` / `F` | 符合寬度（Fit Width）/ 符合整頁（Fit Page） |
| **預覽視窗** | `滑鼠左鍵拖曳` | 頁面大於視埠時自由平移檢視區域 |
| **預覽視窗** | `Shift + 滑鼠滾輪` | 橫向捲動頁面 |
| **預覽視窗** | `PgUp` / `PgDn` / `Home` / `End` | 上一頁 / 下一頁 / 首頁 / 末頁（無橫捲時 `←` `→` 亦可換頁） |
| **預覽視窗** | `R` / `Shift + R` | 順時針 / 逆時針旋轉檢視 90° |

---

## 命名模板 Token 與路徑規則

預設模板：`{yyyy-MM-dd}_{HHmmss}_{seq:000}_{doc}`（模板留空時自動回退為 `{yyyy-MM-dd}_{HHmmss}_{seq:000}`）。

- **日期與時間**：`{yyyy}`、`{MM}`、`{dd}`、`{HH}`、`{mm}`、`{ss}`、`{yyyy-MM-dd}`、`{HHmmss}`、`{datetime}`
- **每日流水號**：`{seq}`、`{seq:000}`（每日從 1 起算，於 SQLite `BEGIN IMMEDIATE` 交易內原子遞增）
- **文件與結果資訊**：
  - `{doc}`：取自 IPP `job-name`（無標題時為 `Job-<id>`）
  - `{user}`：取自 IPP `requesting-user-name`
  - `{profile}`：Profile 名稱
  - `{printer}`：接收該列印工作的虛擬印表機名稱
  - `{pages}`：`PdfPig` 實際解析之輸出頁數
  - `{n}`：檔名碰撞後綴占位（碰撞策略設為 `append` 時自動補 `_2`、`_3`…）
- **安全淨化**：自動替換 Windows 非法字元（`<>:"/\|?*`）、移除結尾空白與句點、避開系統保留裝置名稱（`CON`、`PRN`、`AUX`、`NUL`、`COM1`–`COM9`、`LPT1`–`LPT9`），並依 `最大路徑字元` 截斷主檔名以確保不超過上限且完整保留 `.pdf` 與碰撞後綴。

---

## 目錄與資料存放位置

| 用途 | 預設路徑 | 說明 |
|---|---|---|
| **使用者設定與資料庫** | `%APPDATA%\PrintDrop\` | 存放 `settings.json`、`profiles\<guid>.json`（採 `.tmp` 原子寫入）與 SQLite `history.db`（WAL 模式） |
| **系統暫存與日誌** | `%ProgramData%\PrintDrop\` | 存放接收暫存 `jobs\in\`、失敗留存 `failed\`、非 PDF 隔離 `rejected\` 與每日滾動日誌 `logs\printdrop-yyyy-MM-dd.log`（保留 14 天） |
| **受保護安裝目錄** | `%ProgramFiles%\PrintDrop\` | 首次 UAC 安裝時將 `PrintDrop.exe` 複製至此受保護目錄執行提權印表機註冊 |
| **預設 PDF 輸出位置** | `%USERPROFILE%\Documents\PrintDrop\` | 預設 Profile 的儲存目標資料夾（可依各組 Profile 自由更改） |

---

## 架構概觀（rev4 純 IPP 2.0）

```text
任意 Windows 應用程式（Office / 瀏覽器 / 記事本 / ERP ...）
   │ 列印至虛擬印表機「PrintDrop」
   ▼
Microsoft IPP Class Driver（Windows 11 / WPP 相容）
   │ HTTP/1.1 + RFC 8010/8011 IPP 2.0（http://127.0.0.1:631/printers/PrintDrop）
   ▼
IppListenerService（TcpListener loopback，無需 http.sys urlacl）
   │ 串流檢查 %PDF- 魔數與大小上限 → 落盤 jobs\in\<id>.pdf
   ▼
JobPipeline（Channel 單一消費者串行處理）
   ├─ PdfValidator（PdfPig 結構驗證與讀取頁數）
   ├─ PdfGeometryService（選配 Custom 寬高 / 1:1 或等比縮放 / X·Y 偏移轉換）
   ├─ OutputService（命名 Token 展開 + 碰撞策略 + .tmp 原子寫入）
   ├─ RetentionService（僅對 HistoryStore 在案檔案執行保留修剪）
   └─ HistoryStore（SQLite WAL 紀錄與外部刪除對帳）
```

更詳細的程式碼檔案清單與模組職責請見 [project-structure.md](project-structure.md)。

---

## 已知語意與安全揭露

- **IPP 驅動端紙張快取與 `Custom` 保證機制**：透過 IPP `Get-Printer-Attributes` 會動態宣告標準與 `custom_profile_<w>x<h>mm`（及 `custom_min`／`custom_max`）屬性給 Windows 驅動；然而 `Microsoft IPP Class Driver` 本身可能快取印表機能力或受限於來源端列印對話框。若 Profile 設定為 `Custom` 或設定了非零 `X / Y` 偏移，**PrintDrop 會在存檔前執行無損 PDF 頁面幾何處理**，以保證最終產出的 PDF 具備精確自訂寬高與座標位置。
- **Profile 快照時機**：每個工作套用的 Profile 於 IPP `Create-Job`／`Print-Job` 接收當下進行深層快照；若在 `PrintDrop` 關閉期間列印使工作暫留於 Windows Spooler，將於重新啟動 `PrintDrop` 後由系統重送時套用當時的作用中 Profile。
- **`failed\` 未加密留存風險**：輸出失敗的原始列印 PDF 會留存於 `%ProgramData%\PrintDrop\failed\`（**未加密**文件內容）供重試使用，預設保留 30 天、上限 500 檔；請視機密需求於「一般與安裝」調整上限或點擊「立即清除失敗留存」。
- **本機監聽與輸入隔離**：IPP 伺服器僅監聽 `127.0.0.1:<port>`；收到非 `%PDF-` 開頭之連線內容將拒絕並隔離至 `rejected\`，不寫入歷史紀錄（連續拒絕 3 次會彈出托盤警告）。
- **內建預覽渲染範圍**：內建瀏覽器使用 Windows 原生 `Windows.Data.Pdf` 以高解析度渲染頁面（支援縮放、平移、旋轉與無檔案鎖定），不支援視窗內反白選字複製或 `Ctrl+F` 全文搜尋；有選字／搜尋／直接再印需求時可點擊工具列「**以系統程式開啟**」。

---

## 開發、測試與發佈

本專案使用 **.NET 9 SDK**（Windows Desktop + Windows SDK `10.0.22000.0` WinRT projection）。

```powershell
# 1. 建置整體方案
dotnet build PDFSaver.sln -c Debug --disable-parallel

# 2. 執行全套自動化測試（xUnit：核心單元、PDF 幾何、本機 IPP 端對端、WinForms UI 與預覽測試）
dotnet test PDFSaver.sln --no-build -c Debug --verbosity normal

# 3. 發佈單一檔案獨立執行檔（win-x64）
#   - Standard 標準獨立單檔版：
dotnet publish src/PDFSaver/PDFSaver.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:PublishReadyToRun=false -o publish/win-x64 --disable-parallel

#   - ReadyToRun AOT 預先編譯單檔版（啟動更快，官方支援 WinForms 預先編譯）：
dotnet publish src/PDFSaver/PDFSaver.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:PublishReadyToRun=true -o publish/win-x64-r2r-aot --disable-parallel
```

發佈完成後將輸出單一可攜式執行檔 `PrintDrop.exe`。

### Tag 自動發佈（GitHub Actions）

專案已內建 [release.yml](.github/workflows/release.yml)，只要推送以 `v` 開頭的 Git Tag（例如 `git tag v1.1.0 && git push origin v1.1.0`），GitHub Actions 即會自動在 `windows-latest` 執行 `Release` 測試，同步產出並上傳至 GitHub Release：
- `PrintDrop-<tag>-win-x64-standard.exe` / `.zip`（標準獨立單檔版）
- `PrintDrop-<tag>-win-x64-r2r-aot.exe` / `.zip`（ReadyToRun AOT 預先編譯單檔版）
- `SHA256SUMS.txt`（各執行檔與壓縮包雜湊校驗碼）

---

## 授權條款

本專案採用 [MIT License](LICENSE) 授權釋出（不含任何 GPL／AGPL 相依元件）。
