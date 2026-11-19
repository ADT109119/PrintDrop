# PDF-Saver

Windows 虛擬 PDF 印表機工具：在任何應用程式對「PDF-Saver」列印時，**無須「另存新檔」對話框**，自動將原生 PDF 存入指定資料夾，並提供系統托盤常駐切換 Profile、歷史紀錄瀏覽開啟、保留清理與崩潰續跑。

## 架構特色（rev4 純 IPP 2.0）

- **原生 IPP 2.0 路線**：使用 Windows 內建 `Microsoft IPP Class Driver` 搭配應用程式內建 loopback `TcpListener` HTTP/1.1 + IPP 2.0 伺服器（`127.0.0.1:631`），直接接收 `%PDF-1.7` 原生文件與結構化工作屬性（`job-name`、`requesting-user-name`）。
- **相容 Windows Protected Print Mode（WPP）**：不依賴舊式 v3 PSCRIPT5 驅動，免內附 Ghostscript、免 AGPL 授權負擔，亦無需設定 `netsh http add urlacl`。
- **完整資料與失敗防護**：
  - `PdfPig` 驗證 PDF 結構與精準頁數。
  - SQLite WAL 狀態機與 `BEGIN IMMEDIATE` 每日流水號（崩潰不跳號重複）。
  - 原子寫入目標資料夾；失敗暫存於 `%ProgramData%\PDFSaver\failed\` 並支援改選資料夾重試。
  - 保留策略**僅針對本程式歷史紀錄在案之檔案**進行修剪（資源回收筒或永久刪除），絕不觸碰資料夾中其他未追蹤檔案。

---

## 安裝與使用

1. 執行發佈出的單一執行檔 `PDFSaver.exe`（或於開發環境執行 `dotnet run --project src/PDFSaver`）。
2. 於系統托盤圖示點右鍵開啟「**設定... → 一般與安裝**」，點擊「**安裝印表機**」（或於系統管理員命令列執行 `PDFSaver.exe --install`）。
   - 首次安裝會透過 UAC 提權自動複製至受保護路徑 `%ProgramFiles%\PDFSaver\PDFSaver.exe`，呼叫 WMI `MSFT_Printer.AddByAdaptivePort` 註冊 `PDF-Saver` 虛擬印表機，並自動送出 1 頁列印自測確認端對端運作正常。
3. 之後從任何應用程式（記事本、瀏覽器、Office 等）列印選擇 `PDF-Saver`，PDF 即自動儲存至目前作用中 Profile 的輸出資料夾。

### 命名模板 Token

預設模板：`{yyyy-MM-dd}_{HHmmss}_{seq:000}_{doc}`（模板留空時回退 `{yyyy-MM-dd}_{HHmmss}_{seq:000}`）

- 日期時間：`{yyyy}` `{MM}` `{dd}` `{HH}` `{mm}` `{ss}` `{yyyy-MM-dd}` `{HHmmss}` `{datetime}`
- 流水號：`{seq}` / `{seq:000}`（每日從 1 起算，於 SQLite 交易內原子遞增）
- 工作資訊：`{doc}`（IPP `job-name`）、`{user}`（送印使用者）、`{profile}`（Profile 名稱）、`{pages}`（實測輸出頁數）、`{n}`（碰撞後綴占位）

---

## 已知語意與安全揭露

- **IPP 驅動與版面**：純 IPP 2.0 模式下，實際紙張排版與方向由來源應用程式與 `Microsoft IPP Class Driver` 決定（Profile 內之紙張／方向／DPI／色彩設定會透過 `Get-Printer-Attributes` 宣告給驅動，Windows 驅動端可能短暫快取預設屬性）。
- **Profile 快照時機**：工作所套用的 Profile 於 IPP `Create-Job`／`Print-Job` 接收當下快照；若主程式關閉期間送印使工作暫留 Windows Spooler，將於主程式重啟後自動重送時套用當時的作用中 Profile。
- **`failed\` 未加密留存**：輸出失敗的暫存 PDF 會留存於 `%ProgramData%\PDFSaver\failed\`（**未加密**文件內容），預設保留 30 天、上限 500 檔；可於「一般與安裝」設定留存天數或點擊「立即清除失敗留存」。
- **本機監聽邊界**：監聽綁定於 `127.0.0.1:<port>`，開頭非 `%PDF-` 的請求將自動拒絕並隔離至 `rejected\`，不會進入歷史紀錄。

---

## 開發、測試與發佈

```powershell
# 建置方案
dotnet build PDFSaver.sln -c Debug

# 執行單元與整合測試（xUnit）
dotnet test PDFSaver.sln -c Debug --verbosity normal

# 發佈 win-x64 單一檔案獨立執行檔
dotnet publish src/PDFSaver/PDFSaver.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/win-x64
```
