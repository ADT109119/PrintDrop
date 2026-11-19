# PDF-Saver 設計規格（Spec）rev 3

日期：2026-10-21
狀態：修訂版（吸收 rev2 外部審查），待使用者複審；Spike A/D 前為最終架構候選

> rev2→rev3 變更摘要：
> 1. 單檔自我重啟（`PDFSaver.exe --install` 自我提權）取代雙 exe；提權後
>    安裝至 `%ProgramFiles%\PDFSaver`（受保護路徑，防提權劫持）。
> 2. 印表機管理改用 winspool.drv P/Invoke，移除 PowerShell 子程序依賴。
> 3. 工作區遷移至 `%ProgramData%\PDFSaver`（固定 ASCII 路徑，免疫中文
>    使用者名稱）；設定仍留 `%APPDATA%`。
> 4. 新增 **Spike D**（IPP class driver + 本機 IPP 伺服器，WPP 相容路線）。
>    Spike **A 與 D 先行**，兩者共同決定抓取架構存廢；D 若可行將產生
>    rev4 並移除 PS/Ghostscript 路線。
> 5. 轉換預設路線改為**單階段**候選 `-dFIXEDMEDIA -dPSFitPage`（rev2 的
>    兩階段 distill 降為 fallback，因雙重 distill 品質劣化）。
> 6. Listener 加來源驗證（檔頭白名單）、大小上限、gs 看門狗（Job Object
>    記憶體上限 + 逾時 kill）。
> 7. Profile 改 GUID 為穩定主鍵；歷史列與保留策略定義刪 profile 後的行為。
> 8. 「紙張=事後等比縮放」的語意誠實化：UI/文件揭露 + Installer 將佇列
>    預設紙張設為目前預設 profile 的紙張（安裝時提權完成，執行期不提權）。
> 9. 全檔統一繁體中文。

## 1. 目的與動機

使用者常需把文件「列印成 PDF」，但 Windows 內建的 Microsoft Print to PDF
每次都會跳「另存新檔」對話框，需手動選儲存位置，繁瑣。

本專案建立一台**虛擬印表機**，任何應用程式對它列印時，會**無對話框**地把
內容存成 PDF 到**指定資料夾**，並提供：

- 一個小視窗方便開啟過往列印出的檔案
- 可設定的列印規格（紙張長寬、大小、方向、DPI、色彩等）存成 **profile** 快速切換
- 命名規則、檔案保留最大數量、檔案保留時間等設定

## 2. 範圍與約束（已確認）

| 項目 | 決定 |
|---|---|
| 語言 | **C# / .NET 9** |
| 使用情境 | 單機、單使用者、有登入桌面 |
| 常駐方式 | **系統托盤常駐 + 開機自啟（選填）**；主程式一般權限執行；需要提權的動作由**同一支 exe 以 runas 重啟自己**（見 §5） |
| 開啟過往檔案 | 用**系統預設 PDF 程式**開啟 |
| 抓取路線 | **主線**：in-box PS 驅動「MS Publisher Color Printer」→ Standard TCP/IP Port(127.0.0.1:9100) → App 內建 RAW listener → 內附 Ghostscript。**待驗替代**：Spike D（IPP class driver + 本機 IPP 伺服器，可能直接收 PDF、免 Ghostscript，且 WPP 相容） |
| 轉換引擎 | **內附固定版 Ghostscript**（AGPL；隨包附授權與來源取得方式，見 §13） |
| 多 profile 使用 | **單一印表機 + 托盤切換**；profile 於 **TCP accept 當下**快照（語意見 §6） |
| 歷史記錄 | 記錄**本程式經手的所有工作**（含 Failed/CANCELLED 狀態列）；但**清單所列檔案**僅限本程式產出之 PDF，外部檔案一律不顯示、保留策略絕不觸碰 |
| 測試框架 | **xUnit** |

### 明確不做（YAGNI / 範圍外）
- 不做跨使用者、服務層、無人值守多用戶
- 不自寫 Windows 列印驅動 / port monitor DLL
- 不做內嵌 PDF 預覽、不做縮圖
- 不做「每個 profile 一台印表機」（資料結構預留）
- 不做從零 EMF→PDF 渲染器
- 不做圖形安裝程式（zip 交付 + 自我安裝，見 §13）
- 不做 gs 自動更新檢查（v1 手動替換 `gs\`）

## 3. 已在本機驗證的前置條件（Win11 24H2, build 26100）

- in-box PS 驅動存在：`prnge001.inf` 含 "MS Publisher Color Printer"（選用它，
  黑白/灰階交由 gs 處理，避免 Imagesetter 預設灰階干擾 colorMode）。
- Port monitor "Standard TCP/IP Port" 已註冊；本機 port 9100 目前無人監聽。
- **Microsoft IPP Class Driver 存在**（`prnms012.inf`）→ Spike D 於本機可驗。
- 註冊表未見 WPP（Protected Print Mode）強制政策鍵；但政策可能經其他通路
  下達，故 Spike D 仍為必要驗證而非可選。
- `.NET 9 SDK`（9.0.304）可用；Ghostscript 未安裝 → 內附固定版。

> 部署到他台機器若缺驅動/port monitor 或 WPP 生效，Installer 須明確回報，
> 不得在使用者列印時才暴錯。

## 4. 架構

單一 self-contained exe：`PDFSaver.exe`（一般權限常駐）。提權動作一律
`--install / --repair / --uninstall` 動詞 + runas 自我重啟（§5）。
印表機/佇列操作直接 P/Invoke `winspool.drv`（`AddPrinter`、`AddPrinterPort`
(经 `EnumPrinters`/`XcvData` 或 `SetPrinter` level，實作期定)、`EnumJobs`、
`GetJob`、`SetJob`(含 JOB_CONTROL_RESTART)、`OpenPrinter` 等），
**不依賴 PowerShell 子程序**（免本地化輸出解析；此取代 rev2 决定）。
 winspool 不可行之剩餘動作（如 EnableBIDI）走 WMI `Win32_Printer`。

```
┌────────────────────────────────────────────────────────────────┐
│ PDFSaver.exe（一般權限，Local\ 具名 Mutex 單實例）                │
│                                                                 │
│ TrayIcon / MainWindow ── ProfileManager ── ConfigStore(json)    │
│       │                    (per-profile)                        │
│       ▼                                                         │
│ JobReceiver: TcpListener 127.0.0.1:<port, 預設9100可改>          │
│   accept→驗證檔頭→限量接收→連線關閉=工作完整→串行佇列              │
│       ▼                                                         │
│ JobPipeline（一次一工作，狀態機落盤）                              │
│   Received → Converted → Saved | Failed                          │
│   Convert(gs, 看門狗) → Name/Save → Retention → HistoryIndex     │
│ StartupRecovery: 狀態機對帳續跑 + 佇列殘留工作重送                 │
└────────────────────────────────────────────────────────────────┘
        ▲ 提權路徑（僅安裝/修復/移除）：runas 重啟自身 →
          首次安裝先自我複製到 %ProgramFiles%\PDFSaver 再執行
```

### 元件職責
- **ConfigStore**：`%APPDATA%\PDFSaver\settings.json` + `profiles\<guid>.json`。
- **ProfileManager**：GUID 主鍵 CRUD、目前 profile、預設值、匯入/匯出。
- **JobReceiver**：`TcpListener` 綁定 `127.0.0.1`（僅 loopback）。
  - **來源驗證（軟性）**：接收開頭需命中白名單 `%!`（PS）、`%-12345X`（PJL）、
    `\x04`（Ctrl-D/EOT 前綴）之一，否則關閉連線、寫入 `rejected\` 隔離並 log
    （含來源 PID 嘗試取得）。註：loopback 上任何本機程序/使用者皆可連線，
    此為已揭露的殘餘風險（§14），緩和手段＝檔頭白名單＋大小上限＋gs 沙箱。
  - **限量**：單工作預設 100 MB（可設定），逾上限即中斷並記 Failed。
  - **逾時**：無資料 idle 預設 60 秒（寬鬆，可設定）→ 判不完整；單工作總接收
    上限預設 10 分鐘。
  - 一次只接收一條連線，讀完才收下一條（簡化依據：spooler 對單一印表機
    本就串行送件，實務上不會有真併發連線）。
- **JobContext**（SQLite `jobs` 表）：`id`(ASCII)、接收時間、**profile 快照**
  （profile guid + 完整設定序列化副本）、來源文件名稱（PS `%%Title:` →
    spooler `GetJob` → `Job-<id>` 後備鏈）、狀態機 `Received→Converted→
    Saved|Failed|Cancelled`。**各階段產檔＝暫存名寫入→完成後改名/搬移**（冪等）。
- **ConvertService**：內附 `gswin64c.exe`，固定 `-dSAFER -dBATCH -dNOPAUSE
  -dQUIET`，於 **Windows Job Object** 中執行：記憶體上限 + 總逾時（預設
    120 秒/階段，可設定），逾時 kill 整個進程樹；轉換前檢查磁碟可用空間
    （要求 > 輸入檔大小×3），不足→ Failed。失敗判定＝gs 非零結束碼 **或**
    輸出 PDF 無法開啟 **或** 輸出頁數為 0。
- **OutputService**：命名 token → 最終檔名 → 衝突處理 → 搬入輸出夾。
- **RetentionService**：範圍與規則見 8.2。
- **HistoryIndex**：SQLite（WAL）；`history` + `jobs` + `seq_counters` 表。
- **StartupRecovery**：①依 `jobs` 狀態機 + 暫存檔對帳，未完成者從最後成功
  階段續跑；②佇列殘留工作 `SetJob(RESTART)` 重送（若 Spike A 證實 spooler
  對連線拒絕會自行按間隔重試，此步可能多餘，屆時移除）。
- **Installer（同 exe 之動詞）**：§5。
- **SingleInstance**：`Local\PDFSaver.SingleInstance` Mutex（單互動工作階段）。
- **MainWindow / TrayIcon / Settings**：UI。

## 5. 安裝 / 提權模型（無雙 exe，防提權劫持）

主程式一般權限執行。設定頁「一般」的 安裝/修復/移除 →
`Process.Start` 自身 `--install` 動詞 + `runas`（UAC 一次）。

**提權路徑安全**：提權後的第一個動作是檢查自己執行的位置——若不在
`%ProgramFiles%\PDFSaver\`（惡意程式可能置換使用者目錄中的 exe 骗取 UAC），
則先把自身與 `gs\` 複製安裝到 `%ProgramFiles%\PDFSaver\`，並**從該受保護
路徑重新啟動**執行後續安裝。autostart（HKCU Run）永遠指向 Program Files
副本。無簽章憑證時此為最低可行防護；若未來取得 Authenticode 憑證可加強。

安裝流程（全部 winspool/WMI，於提權实例執行）：
1. `AddPrinterDriver` 安裝 "MS Publisher Color Printer"（in-box，經驅動
   INF 路徑；不可用→依 §14 替代順序提示）
2. 建立 Standard TCP/IP Port `PDFSaver-9100` → 127.0.0.1:9100，RAW，
   SNMP 關閉（SMART 設定以 Spike A 實測為準）
3. `AddPrinter` 建立 "PDF-Saver" 於該 port；`Win32_Printer.EnableBIDI=false`
   （BIDI 是**印表機屬性**非 port 參數——修正 rev2 誤述）
4. 依預設 profile 將**佇列預設紙張**設為該紙張（見 §7 誠實聲明；執行期
   切換 profile 不再改佇列，故執行期永遠不提權）
5. autostart（HKCU Run，選填預設開）；建立 `%ProgramData%\PDFSaver\*` 與
   `%APPDATA%` 設定（一般權限即可建立，ProgramData 預設 ACL 允許使用者
   建立子目錄）
6. **安裝自測**：以 `System.Drawing.Printing.PrintDocument`（指定
   `PrinterSettings.PrinterName="PDF-Saver"`，繪製 1 頁測試內容）送印——
   不用 `notepad /p`（打錯印表機）也新版 Notepad `/pt` 不可靠（Win11 新
   Notepad 已知問題）→ 驗證 listener 收到且 PDF 產出 → 清理。
   失敗顯示明確原因（驅動缺失/port monitor 缺失/埠占用/gs 缺失/WPP 阻擋）。

- **Repair**：逐項重驗並修正偏移（印表機被移除、port 消失、gs 檔破損、
  Program Files 副本過舊 → 自動升級複製）。
- **Uninstall**：移除印表機+port，保留使用者檔案與設定，選填移除 autostart。

## 6. 資料流（單一工作）與快照語意

1. 任意程式 →「PDF-Saver」→ spooler → TCP 連線 127.0.0.1:9100
2. JobReceiver：accept → 建 JobContext（**在此刻快照目前 profile**）→
   邊收邊驗證檔頭/累計大小 → 寫 `%ProgramData%\PDFSaver\jobs\in\<id>.ps`
   → 連線關閉 → 完整性軟檢查（見下）→ 解析 `%%Title:` → 排入串行佇列
3. ConvertService（用該工作之 profile 快照）：單階段
   `gs -dFIXEDMEDIA -dPSFitPage -dDEVICEWIDTHPOINTS/HEIGHT + profile 參數`
   （最終參數以 Spike B 為準；fallback 兩階段見 §7）
4. OutputService：token → 檔名（衝突處理）→ 搬入輸出夾
5. RetentionService（套用於該 profile；見 8.2）
6. HistoryIndex 寫 Saved；氣球通知
7. 成功→刪除 `jobs\in\<id>.ps`；失敗→ `failed\<id>.ps`

**快照語意（明示接受之限制）**：profile 綁定於 **TCP accept 當下**。若 App
離線期間使用者列印，工作滯留 spooler，App 重啟重送後才 accept → 快照為
**重送時刻**的目前 profile，非按列印鍵時刻。UI 文件如實註明。

**完整性判定（多訊號，取代 rev2 之 %%EOF 獨斷）**：連線正常關閉為基準；
`%%EOF` 結尾為**軟訊號**（PJL 前綴/Ctrl-D 尾等變體不可靠，以 Spike B 老實
記錄真實輸出結尾構成）；硬判準＝gs 轉換成功結束碼 + 輸出頁數 ≥ 1 + 大小
> 0。任何一项不過 → Failed（留存 `.ps` 可重試）。零字節流→ Cancelled，僅
log。

## 7. Profile 模型

`%APPDATA%\PDFSaver\profiles\<guid>.json`，`id` 為 GUID（穩定主鍵），
`name` 僅供顯示：

```json
{
  "id": "b8a1...-guid",
  "name": "A4 高畫質",
  "paper":  { "preset": "A4", "widthMm": 210, "heightMm": 297,
              "orientation": "auto|portrait|landscape" },
  "output": { "folder": "D:\\Printed", "dpi": 300,
              "colorMode": "auto|color|gray",
              "imageDownsample": 150, "compressJpeg": true, "embedFonts": true },
  "naming": { "template": "{yyyy-MM-dd}_{HHmmss}_{seq:000}_{doc}",
              "collision": "append|overwrite|fail",
              "maxPathChars": 200, "sanitize": "strict" },
  "retention": { "enabled": true, "maxFiles": 200, "maxAgeDays": 30,
                 "mode": "recycle" }
}
```

### 7.1 紙張大小的誠實聲明
因為執行期不改佇列 form，來源應用程式（Notepad/Chrome…）依**佇列預設紙張**
排版，本程式只做**等比縮放貼合**。這不等於「以目標紙重新排版」，邊界會一併
縮放。因緣：安裝時（提權）已把佇列預設紙張設為預設 profile 的紙張，多數
情境兩者一致；若 profile 紙張 ≠ 佇列紙張，UI 在該 profile 編輯頁顯示明確
警告圖示。此限制必須寫入 UI 提示與 README。

### 7.2 gs 參數對應（Spike B 覆核後定案）
- **尺寸貼合（主線單階段）**：`-dFIXEDMEDIA -dPSFitPage
  -dDEVICEWIDTHPOINTS=<w*72/25.4> -dDEVICEHEIGHTPOINTS=<h*72/25.4>`。
  已知限制：固定設備尺寸對**所有頁**一視同仁，混合橫直頁檔案中與目標方向
  不符之頁會被縮到很小——列入已知限制與手動測試。
  **fallback（單階段不可行時）**：兩階段 ps→pdf（原尺寸）→ pdf→pdf
  （`-dFIXEDMEDIA -dPDFFitPage`），代價＝雙重 distill 品質劣化（圖片重壓、
  字型重處理），僅為最後手段。
- `orientation:"auto"`：PS 輸入下 AutoRotatePages 係依**文字方向**決定旋轉，
  **不等於**依長寬比貼合紙張——Spike B 必須實測混合方向檔案，若不符需求
  則 auto 降為「依 profile 固定直向/橫向」並在 UI 說明。
- `dpi` → `-dColorImageResolution=<dpi> -dGrayImageResolution=<dpi>
  -dMonoImageResolution=<dpi>`（僅影響點陣化與圖片解析度；向量內容不受影響，
  UI 如實說明）
- `imageDownsample` → `-dDownsampleColorImages=true
  -dColorImageDownsampleType=/AverageSample -dColorImageDownsampleThreshold=1.0
  -dColorImageMinResolution=<值>`（Gray 同組參數；確切參數 Spike B 調）
- `compressJpeg` → true：`-dColorImageFilter=/DCTEncode`；false：`/FlateEncode`
- `colorMode`：`color`→`-dColorConversionStrategy=/sRGB -dProcessColorModel=/DeviceRGB`；
  `gray`→`-dColorConversionStrategy=/Gray -dProcessColorModel=/DeviceGray`；
  `auto`→ 不給 strategy（pdfwrite 預設）。**v1 無 mono**。
- `embedFonts` → true：`-dEmbedAllFonts=true -dSubsetFonts=true`；
  false：`-dEmbedAllFonts=false`。CJK 是否轉 Type3 以 Spike B 檢查。

### 7.3 Profile 生命週期
- 歷史列存 `profile_id + profile_name_display`（顯示名快照）。
- **刪除 profile**：歷史列保留、仍顯示原名；該等列的保留修剪改用
  `settings.json` 的**全域保留回退**（retention 欄位同語意，預設
  enabled=false）。切換 profile 立即影響之後**accept** 的工作；已接收工作
  用各自快照。

## 8. 命名 / 保留 / 歷史 / 設定頁

### 8.1 命名 token
`{yyyy} {MM} {dd} {HH} {mm} {ss}` · `{datetime}` · `{seq}`/`{seq:000}`
（每日計數，存 `seq_counters(day, value)`，於 SQLite
`BEGIN IMMEDIATE` 交易內遞增，崩潰不跳號重複）· `{doc}`（`%%Title:`→
spooler 名稱→`Job-<id>`）· `{user}` · `{profile}` · `{pages}`（**讀輸出
PDF**，不用 spooler 頁數）· `{n}`（防衝突後綴）· 純文字。非法字元自動
取代；模板留空 → `{yyyy-MM-dd}_{HHmmss}_{seq:000}`；設定頁即時預覽。
（無 `{copies}`：PS 驅動已把副本展開進資料流，語意不可靠。）

### 8.2 保留策略
- **範圍**：僅修剪 HistoryIndex 記錄在案的檔案；**絕不觸碰**輸出資料夾中
  非本程式記錄的檔案。
- 各 profile 一套（folder+規則）；profile 已刪者走全域回退（7.3）。
- 觸發點：每次 Saved 後 + 啟動時。`maxFiles` 保留最新；超過 `maxAgeDays`
  者依 `mode` 處置；列同步移除。
- **預設**：`enabled=true, maxFiles=200, maxAgeDays=30, mode=recycle`；
  選 `delete` 時 UI 需二次確認（永久刪除警告）。
- 暫存治理：`jobs\in\*.ps` 成功即刪；`failed\*.ps` 保留天數可設定（預設
  30，0=只留手動清除），上限 500 檔，超出由舊至新清理並記 "purged" 列。
- **敏感內容揭露**：`failed\*.ps` 為**未加密**的文件內容，設定頁明確說明，
  並提供「立即清除失敗留存」按鈕（既有）。

### 8.3 歷史視窗（主視窗）
- ListView：**名稱 · 時間 · 大小 · 頁數 · 來源文件 · Profile · 狀態**
  （Saved/Failed/Cancelled/Purged 以狀態欄+濾窗）+ 文字過濾
- 雙擊開啟（系統預設）；右鍵：開啟/開啟資料夾/複製路徑/檔案總管顯示/內容/
  刪除；Failed 列另有**重試**：依留存 `.ps` + 快照重跑；若失敗原因是輸出
  夾失効，重試前彈窗允許**改選資料夾**（覆寫快照之 folder，其餘參數沿用）。
- 工具列：重新整理 · 開啟輸出資料夾 · 切換 profile · 設定。
- 外部刪除對帳：刷新時實體不存在→列標 "Purged(external)"，不動實體。

### 8.4 設定頁
- **Profile**：CRUD + 紙張（含 7.1 警告）/DPI/色彩/圖片/命名/保留，預設標記
- **一般**：autostart、接收埠號、印表機名稱、失敗留存天數+立即清除、
  gs 版本、安裝/修復/移除（觸發自我提權）、匯入/匯出設定、重設

## 9. 錯誤處理（原則：工作絕不無聲消失）

| 情境 | 處理 |
|---|---|
| gs 失敗/輸出不可開/頁數 0 | `.ps`→`failed\`，Failed 列+氣球；「重試」由存檔 `.ps` 重跑（資料夾失效可改選） |
| **gs 逾時/記憶體超限（看門狗）** | kill 進程樹→Failed（reason=timeout/oom）；連續 3 次逾時 → 托盤警告提示檔案異常 |
| 檔頭不符白名單 | 拒絕連線+隔離 `rejected\`+log（不進歷史）；連續多次 → 托盤警告（可能有其他程式誤連此埠） |
| 超過大小上限 | 中斷連線→Failed（reason=size-limit） |
| idle 逾時/連線中途斷 | Cancelled/Failed 視 `%%EOF` 軟訊號與大小判定；部分檔入 `failed\` 標記 |
| 磁碟不足 | 轉換前預檢（需 >輸入×3）+ gs 失敗捕捉 → Failed |
| 埠被佔用 | 托盤警告+通知；一般分頁改埠重試；Repair 重建 port |
| App 未執行時列印 | spooler 滯留；重啟後重送（Spike A 定案是否需手動 RESTART） |
| 輸出夾被刪/不可寫 | 托盤警告色+通知；Failed 列可改夾重試 |
| 當機重啟 | 狀態機+暫存檔對帳續跑（暫存名→改名，冪等） |
| spooler 服務重啟 | 重連/重綁 listener 不受影響（listener 非依賴 spooler）；佇列殘留走 StartupRecovery |

## 10. 目錄佈局（工作區固定 ASCII）

```
%ProgramFiles%\PDFSaver\        # 提權安裝位置（防提權劫持，§5）
   PDFSaver.exe
   gs\gswin64c.exe + lib\       # 內附固定版（含 VERSION.txt）
%ProgramData%\PDFSaver\         # 工作區：一律 ASCII，免疫中文使用者名稱
   jobs\in\<id>.ps              # 接收中/待處理（id=ASCII）
   jobs\out\<id>.pdf            # 轉換暫存（搬移後即刪）
   failed\<id>.ps               # 失敗留存（§8.2 治理）
   rejected\                    # 檔頭不符之隔離區（log only）
   logs\                        # 滾動 log
%APPDATA%\PDFSaver\             # 使用者層（可含中文，不餵 gs）
   settings.json                # 全域：目前 profile、埠號、autostart、保留回退…
   profiles\<guid>.json
   history.db                   # SQLite(WAL)：history/jobs/seq_counters
<各 profile 輸出資料夾>
```

規則：**任何傳給 gs 的路徑只允許來自 `%ProgramData%\PDFSaver`**（開源時
以單元測試鎖死此不變量）。開發/測試可用 settings 覆寫 workRoot 與 gs 路徑。
「中文使用者名稱」列入手動測試清單（即使架構已免疫，仍驗證一次）。

## 11. 測試策略

- **單元**（純邏輯）：命名引擎、sanitizer、衝突、保留修剪、profile
  序列化/快照/GUID 主鍵、狀態機遷移、`%%Title:` 解析、**gs 路徑純 ASCII
  不變量**。90%+。
- **整合**：TCP 假送件器依序灌 fixture `.ps`（快速 3 連發驗證串行消化）；
  當機恢復（各狀態殺進程→重啟續跑）；idle 逾時；檔頭拒絕；大小上限。
- **手動清單**：乾淨 VM 安裝/修復/移除；Notepad/Word/Chrome 實印；
  **中文使用者名稱**；**超大檔（100+ 頁 / 大圖）**；**gs 逾時觸發 kill**；
  **磁碟滿**；**spooler 服務重啟**（列印中/待處裡時）；App 關閉時列印→
  重啟重送；埠占用；輸出夾失效；混合橫直頁；灰階/黑白輸出；CJK 字型輸出。
- 框架：**xUnit**。

## 12. Ghostscript 治理與安全

- 版本釘選於 `%ProgramFiles%\PDFSaver\gs\`（含 VERSION.txt），不用系統 gs。
- 固定參數含 `-dSAFER -dBATCH -dNOPAUSE -dQUIET`。
- **看門狗**：Job Object 執行——總逾時（預設 120 秒/階段，可設定）、處理
  進程記憶體上限（Job Object `ProcessMemoryLimit`，預設 2 GB）、逾時/超限
  kill 整個進程樹。
- 更新＝手動替換 `gs\`（README 說明；處理不受信 PS 內容，建議保持更新）。
  v1 不做自動更新檢查。
- 已揭露事實：`-dSAFER` 非絕對沙箱（gs 有 CVE 史），故另設檔頭白名單與
  大小上限於**轉換之前**把關。

## 13. 封裝與授權交付

- 單一 **self-contained**（win-x64）`PDFSaver.exe` + `gs\` 目錄 + LICENSES\，
  zip 交付；首次 `--install` 自我複製到 Program Files（§5）。
- **AGPL 合規**（zip 分發即構成分散）：隨包附 `LICENSES\gs-AGPL.txt` 全文
  ＋ `SOURCE-OFFER.txt`（PDF-Saver 原始碼與 gs 原始碼取得方式/網址或附
  來源光碟說明）。README 顯著標示。
- 開發期直接執行 exe（免安裝），settings 覆寫路徑。

## 14. 風險與替代方案

- **WPP（Windows Protected Print Mode）**：啟用後僅准 Mopria/IPP class
  驅動，PS 驅動路線可能整體失效，且 MS 對舊式 v3 驅動淘汰持續推進。
  → **Spike D 為第一优先對策**；本機未偵測到 WPP 政策（§3），但其他
  機器/未來更新可能啟用。Installer 偵測到 AddPrinterDriver 被拒時明確提示
  WPP 原因與 IPP 替代路线（Spike D 實作後）。
- **抓取層替代順序**：①Spike D IPP 直接收 PDF（最簡，免 gs）→ ②主線
  TCP/PS+gs → ③LPR port + 內建 mini-LPRd（RFC1179 子集，Spike A 的
  SMART 干擾 fallback）。
- **Listener 殘餘風險（揭露）**：loopback 9100 上任何本機程序/使用者皆可
  送檔；緩和＝檔頭白名單+大小上限+gs 沙箱+看門狗；可改非標準埠降低掃描
  命中率。單機單使用者情境接受此風險。
- **雙重 distill 風險**：兩階段僅為 fallback（§7.2）。
- **MVP 對照組（記錄不採用）**：MS Print To PDF 驅動 + port 指固定檔——
  免 gs 但控制力弱且有覆寫問題。
- **後續（非 v1）**：一 profile 一印表機；內嵌預覽/縮圖；MSIX/Inno；自動
  更新； Authenticode 簽章；自寫 port monitor DLL（僅當需脫離 spooler）。

## 15. Spike（實作計畫第一站；A 與 D 先行，結果回填本規格）

| Spike | 內容 | 通過標準 / 決策 |
|---|---|---|
| **A. TCP 抓取層**（先行） | 建 TCP port 各組合（SMART 開/關、SNMP 關）→ listener 收真實驅動輸出；App 關閉→連線 refused 時印表機是否被標 Offline、spooler 自動重試間隔與最終行為；重啟後 `SetJob(RESTART)` 重送 | 3 份連續工作各自完整可辨；refused→重啟後 100% 重送成功；若 spooler 自行重試可靠 → 移除 StartupRecovery 重送步驟；SMART 干擾 → 切 LPR fallback 並驗之 |
| **D. IPP 路線**（先行，與 A 並行） | 建 "Microsoft IPP Class Driver" 印表機指向本機假 IPP 伺服器（`http://localhost:631/`）：Print-Job 收 `application/pdf` 或 raster 的實際格式、紙張/色彩能否由 client 或 server 驅動、WPP 啟用下可否註冊與使用 | 若可行且保真 → **rev4 改版**：刪 PS/gs/兩階段全部章節，HistoryIndex/保留/命名章節保留；若 raster → 評估渲染成本；不可行 → 主線 A 定案 |
| **B. 轉換層** | 真實 PSCRIPT5 輸出（Word/Notepad/Chrome；直/橫/圖片/CJK）：`-dPSFitPage` 單階段可用性與品質、PJL 前綴 `%-12345X@PJL` 是否被 gs 接受、真實輸出結尾構成（%%EOF/Ctrl-D）、AutoRotatePages 對混合橫直頁之行為、gray 參數、CJK 是否轉 Type3、`%%Title:` 實際內容 | §7.2 每條參數映射以實測寫定；混合頁限制確認後更新 UI 文案 |
| **C. 印表機管理 API** | winspool P/Invoke 全流程：AddPrinterPort(TCP)/AddPrinter/EnableBIDI(WMI)/EnumJobs/GetJob/SetJob(RESTART)；一般權限下讀佇列與重送 | 全程不需 PowerShell 子程序；一般權限可讀佇列+重送 |

**決策閘**：A 或 D 任一通過即有可交付主線；兩者全滅 → 回到設計階段
（此時才評估自寫 port monitor DLL，屆時抓取層用 Rust/C++ 原生）。
