# Spike Findings（2026-10-28 / 實測日 2026-11-19）

機器：Win11 24H2 build 26100 / .NET SDK 9.0.304 / 實測 gs 版號：`10.02.1`（本機 `C:\Program Files\File Converter` 複製；因網路對 `release-assets.githubusercontent.com` 連線逾時且 Artifex `gs10080` 僅提供 `gs10080w64.exe`，若採 gs 路線，正式打包須替換為經 `SHA512SUMS` 驗證之官方 `10.08.0+`）

---

## A 抓取層（TCP RAW + `MS Publisher Color Printer`）

| 項目 | 觀察值 | 判定 |
|---|---|---|
| 3 連發各自成檔（無交錯） | `job-001`（text 2p）：`57,449 B`（`93ms`）；`job-002`（cjk 1p）：`50,740 B`（`22ms`）；`job-003`（image 1p）：`34,170 B`（`35ms`） | **PASS** |
| magic／尾 markers | 5 份實印樣本開頭皆為 `%!PS-Adobe-3.0`（`magic=%!PS`，無 PJL 前綴）；結尾皆為 `has-%%EOF+CtrlD`（`%%EOF` + `\x04`） | **已實測確認** |
| SNMP on 的工作延遲 | `PDF-Saver-Spike2`（`SNMPEnabled=True`）：**`STALLED > 60s`**（`JOB id=48` `size=2920` 滯留未建立 TCP 連線；印表機狀態 `extended=7`、`printerStatus=1`、`detectedError=9`、`workOffline=False`）。對照 `SNMPEnabled=False` 僅 `22–93 ms`。 | **正式 TCP 路線必須強制 `SNMPEnabled=false`** |
| refused 後 spooler 行為 | `JOB id=44`（無監聽器）：0–64s 維持 `status=正在列印`（`printerStatus=4`、`detectedError=2`）；約 **69s** 轉為 `status=錯誤 \| 正在列印`（`extended=9`、`printerStatus=1`、`detectedError=1`）。**`WorkOffline` 始終為 `False`**。 | **不標 Offline** |
| 重啟 listener 後是否自動送達 | **是**。`11:45:27.238` 重啟監聽器後，**未下 `SetJob(RESTART)`** 即於 **~1 秒內（`11:45:28`）自動重送完成**（`33,573 B`、`dur=21ms`），佇列清空且狀態自癒（`printerStatus=3`、`detectedError=0`）。 | **自動重試可靠** |
| `SetJob(RESTART)` 是否需要／有效 | 不需要（自動重試可靠，可僅留作手動保險）；以一般權限實測 `JOB_CONTROL_RESTART = 4` 有效（`ok=True err=0`）。 | **PASS（可選保險）** |

---

## B 轉換層（Ghostscript `10.02.1`，5 份樣本 × 8 組參數＝40 次全數 `exit=0`）

| combo | fixture | exit | bytes | 秒 | MediaBox / 尺寸 | 判定 |
|---|---|---:|---:|---:|---|---|
| `raw` | `job-001` / `job-002` / `job-003` / `cjk100p` / `landscape-text` | 0 | 15,124 / 12,436 / 7,303 / 886,764 / 8,593 | 0.2 / 0.2 / 0.2 / 0.4 / 0.2 | `595.0x842.0pt (209.9x297.0mm)` | PASS |
| `fitA4` | 同上 | 0 | 15,210 / 12,545 / 7,382 / 889,404 / 8,678 | 0.2 / 0.2 / 0.2 / 0.4 / 0.2 | `595.3x841.9pt (210.0x297.0mm)` | **PASS（單階段成立）** |
| `fitA4autorot` | 同上（`-dAutoRotatePages=/PageByPage`） | 0 | 15,239 / 12,623 / 7,417 / 894,246 / 8,709 | 0.2 / 0.2 / 0.2 / 0.4 / 0.2 | `595.3x841.9pt (210.0x297.0mm)` | PASS |
| `fitLetter` | 同上 | 0 | 15,186 / 12,599 / 7,435 / 896,928 / 8,655 | 0.2 / 0.2 / 0.2 / 0.4 / 0.2 | `612.0x792.0pt (215.9x279.4mm)` | PASS |
| `2stageA4` | 同上 | 0 | 11,930 / 10,956 / 7,376 / 895,437 / 8,733 | 0.3 / 0.3 / 0.3 / 0.8 / 0.3 | `595.3x841.9pt (210.0x297.0mm)` | 備案耗時約 2 倍 |
| `gray` | 同上 | 0 | 15,180 / 12,496 / 7,355 / 890,523 / 8,658 | 0.2 / 0.2 / 0.2 / 0.4 / 0.2 | `DeviceGray=1, DeviceRGB=0`（`raw` 為 `DeviceGray=0`） | PASS |
| `noembed` | 同上 | 0 | 15,140 / 10,128 / 7,323 / 653,312 / 8,617 | 0.2 / 0.2 / 0.2 / 0.4 / 0.2 | `cjk100p` 出現未嵌入 `TT*` 字型、檔體縮減 26.5% | 建議預設 `embedFonts=true` |
| `jpeg300` | 同上 | 0 | 15,175 / 12,499 / 7,353 / 886,573 / 8,652 | 0.2 / 0.2 / 0.2 / 0.4 / 0.2 | `595.0x842.0pt (209.9x297.0mm)` | PASS |

- **CJK `TYPE3`**：`job-002` 與 `cjk100p` 實測 **`TYPE3=False`**（`ObjStm=0`，無物件流遮蔽），實際輸出為 `/Subtype/Type1` + `/Subtype/Type1C` CFF 子集（如 `FBAKVF+TT622o00`）。`cjk100p` 100 頁單階段轉換僅需 `0.4s`。
- **`%%Title:` 存在與範例值**：5 份樣本第 2 行均穩定出現（`%%Title: PDFSaver-Spike-text-2p`、`%%Title: PDFSaver-Spike-cjk-100p`、`%%Title: PDFSaver-Spike-text-1p-L` 等）。
- **`AutoRotatePages` 對橫頁實際行為**：
  - Plan 1 原寫 `-dAutoRotatePages=/Auto` 在 Ghostscript 不合法（實測報 `Unrecoverable error: rangecheck in .putdeviceprops`，exit `255`）；合法值為 `/PageByPage`、`/All`、`/None`。
  - `landscape-text.ps` 標頭含 `%%Orientation: Landscape` 與 `%%ViewingOrientation: 0 1 -1 0`，且 `raw`、`fitA4`、`fitA4autorot`、`2stageA4`、`fitLetter` 輸出頁面皆帶 **`/Rotate 90`**（`pdfwrite` 預設即等同 `/PageByPage`，依文字方向旋轉頁面，MediaBox 仍維持直式 `595.3x841.9pt`）。

---

## C 管理層（一般權限驗證）

- **一般權限可用矩陣（`PDF-Saver-Spike`）**：
  - `jobs`（WMI `Win32_PrintJob`）：`exit=0`
  - `status`（WMI `Win32_Printer`）：`exit=0`
  - `restart`（`winspool.drv` `SetJob`，`JOB_CONTROL_RESTART=4`）：`exit=0`、`ok=True err=0`
  - `cancel`（`winspool.drv` `SetJob`，`JOB_CONTROL_CANCEL=3`）：`exit=0`、`ok=True err=0`；**注意**：port 無回應且工作處於 `正在列印` 時，`JOB_CONTROL_CANCEL(3)` 僅將工作標為 `正在列印 | 重新開機` 而未立即清除；改用 `Remove-PrintJob`（底層對應 `JOB_CONTROL_DELETE=5`）於一般權限可立即刪除清空佇列。
- **`EnableBIDI` WMI 屬性**：**存在**，本機預設為 `False`，TCP/RAW 傳輸全程順暢（僅在 Repair 檢查顯示即可）。
- **API 修訂發現**：WMI `Win32_Printer` 無 `AddPrinter` 靜態方法，建立印表機改用 `CreateInstance()` + `Put(UpdateOrCreate)`，主鍵為 `DeviceID`（非 `Name`）、錯誤屬性為 `DetectedErrorState`（非 `DetectionStatus`）；`Win32_PrintJob` 提交時間屬性為 `TimeSubmitted`（非 `SubmitTime`）。
- **管理層最終結論**：WMI（提權安裝期 CRUD）＋ WMI / `winspool.drv`（一般權限佇列讀取與控制，刪除工作使用 `JOB_CONTROL_DELETE=5`），**全程無需 PowerShell 子程序**。

---

## D IPP 路線（`Microsoft IPP Class Driver` + 本機 loopback IPP 2.0 伺服器）

- **安裝路徑結果**：
  - 初版最小 IPP 伺服器缺少 `printer-uuid` 等屬性時，Windows 11 GUI 退回舊式 IPP 1.0 `Internet Port` 且驅動清單不顯示 `Microsoft IPP Class Driver`。
  - 補齊 Windows 11 IPP 2.0 探詢所需的 21 項屬性（含 `printer-uuid`、`printer-device-id`、`document-format-preferred`、`mopria-certified`、`media-type-supported`、解析度與 PWG Raster 支援屬性等）後，透過 `Add-Printer -IppURL "http://localhost:631/printers/PDFDirect"` 成功建立印表機 `PDFDirect`（驅動：`Microsoft IPP Class Driver`、連接埠：`WSD-1d6aa6d3-1072-4849-b113-f4380aac8b3a`、狀態：`Normal`）。
- **協定與屬性交換**：
  - 每次送印實測完整執行：`Get-Printer-Attributes (0x000B)` → `Validate-Job (0x0004)` → `Create-Job (0x0005)` → `Send-Document (0x0006)` → `Get-Job-Attributes (0x0009)`。
  - `Validate-Job` / `Create-Job` 直接附帶結構化屬性：`job-name`（即文件標題）、`requesting-user-name`、`media`、`orientation-requested`（直 `3`／橫 `4`）、`print-color-mode`、`printer-resolution`。
- **實測傳輸格式與保真度**：
  - `document-format = application/pdf`，`magic = %PDF`（實為原生 **`%PDF-1.7`**，以 `%%EOF` 結尾，`ObjStm=0`，Ghostscript `-sDEVICE=nullpage` 檢驗全數 `exit=0`）。
  - **CJK 2 頁**：`53,869 B`，`MediaBox = 595.2x841.9pt (210.0x297.0mm) x2`，`COUNT 2`，`TYPE3=False`、**`TYPE0=True`（`/Subtype /CIDFontType2` + `/Subtype /Type0`）**。
  - **橫向 1 頁**：`21,903 B`，**`MediaBox = 841.9x595.2pt (297.0x210.0mm) x1`**（**原生真橫向頁面**，`/Rotate 0`），`COUNT 1`。
  - **3 連發測試**：`4.93s` 全部獨立送達（`43,714 B` 2p、`27,051 B` 1p、`22,800 B` 1p），無交錯，皆為原生 `%PDF-1.7`。
- **spooler 狀態輪轉與離線恢復**：
  - 正常連線下於 `Send-Document` 後約 2 秒經 `Get-Job-Attributes`（回報 `job-state=9`）轉為佇列清空。
  - 伺服器關閉時送印：`doc.Print()` 探詢耗時 `12.8s` 後入列（`JOB id=54`，`33,929 B`），約 9 秒內轉 `錯誤 | 正在列印`（`extended=9`、`printerStatus=1`、`detectedError=1`、`workOffline=False`）。
  - 重新啟動 `ipplist`（`13:28:11.586`）後，Windows spooler **未經任何手動 `RESTART` 即於 `0.65 秒`內（`13:28:12.224`）自動重新探詢並完整送達**（`21,959 B` `%PDF`、`595.2x841.9pt`、`COUNT 1`），佇列清空且狀態自癒（`printerStatus=3`、`detectedError=0`）。
- **判定**：**全面成立（FULL PASS）**

---

## 決策閘（勾選）

- `[x]` **D 成立 → 撰寫 rev4 規格（刪 PS/gs），Plan 2 依 IPP 路線**
- `[ ]` D 部分成立 + A PASS → 主線 A（PS+gs），D 記錄為備援
- `[ ]` A PASS（D 死）→ 主線 A：§7.2 依矩陣定案（單階段 fitPage 與否）
- `[ ]` A FAIL 且 LPR fallback 未驗 → 加驗 LPR；LPR 過 → 改 LPR 主線
- `[ ]` 全滅 → 回設計階段（port monitor DLL，原生抓取層）

> 說明：Spike A/B/C 亦全部通過（保留作為完整實證的備援路線）；但 Spike D 能直接從 Windows 原生 `Microsoft IPP Class Driver` 取得 `%PDF-1.7`（含原生真橫向 MediaBox、`CIDFontType2` CJK、結構化 `job-name`，且原生相容 WPP），使整體方案可免除 Ghostscript 執行檔封裝、AGPL 散佈義務與 PostScript CVE 看門狗風險。進入 Plan 2 前僅需與使用者最終確認：採純 IPP（rev4，完全移除 gs），或保留 gs 僅作為選配 PDF 後處理器。

---

## 對 rev3 的 Amendment（Plan 2 / rev4 沿用）

1. **抓取層與安裝層（WPP 相容主線）**：改採本機 loopback IPP 2.0 伺服器（`http://localhost:<port>/printers/PDFSaver`）搭配 `Microsoft IPP Class Driver`；安裝期以提權執行 `netsh http add urlacl`（或內建 HTTP API `HttpSetServiceConfiguration`）與 `Add-Printer -IppURL`（或對應 WMI/Win32 API）註冊印表機。**若純採 rev4，移除 `PScript5`、`Standard TCP/IP Port` 與 Ghostscript 全部相依。**（備援 A 路線之 CRUD 亦修正為 WMI `Put()` + `DeviceID` + `SNMPEnabled=false`）。
2. **`StartupRecovery` 步驟簡化**：Spike A（~1s）與 Spike D（~0.65s）皆證實伺服器重啟後 Windows spooler 會自動偵測並重送滯留工作，原設計的啟動自動 `SetJob(RESTART)` 步驟可移除（保留為手動修復按鈕即可）；另強制取消工作中佇列項目須用 `JOB_CONTROL_DELETE = 5`，而非 `JOB_CONTROL_CANCEL = 3`。
3. **紙張／方向／色彩／DPI 語意**：IPP 2.0 路線可由本機 IPP 伺服器透過 `Get-Printer-Attributes` 動態宣告目前 profile 的 `media-default`、`print-color-mode-default`、`printer-resolution-default`（須注意 Windows 驅動可能快取屬性，實際行為於 rev4 細部設計時鎖定），且產出原生真橫向 PDF（非直式加 `/Rotate 90`）；若維持純 IPP 無 gs 架構，則移除「事後等比縮放／強制降採樣／不嵌入字型」選項。
4. **`%%Title:` 與 A 路線參數（備援記錄）**：IPP 路線直接讀取 `Validate-Job` / `Create-Job` 的 `job-name` 與 `requesting-user-name` 屬性，免解析 `%%Title:`；若切換回 A 路線，則沿用 `%%Title:`、單階段 `-dFIXEDMEDIA -dPSFitPage`、`-dAutoRotatePages=/PageByPage`（禁用 `/Auto`）與 `embedFonts=true`。
