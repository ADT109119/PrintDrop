# 專案架構說明（Project Structure）

本文件記錄 PDF-Saver 專案的目錄與檔案架構，以及各檔案的功能說明。每次新增、編輯或刪除檔案時，請同步更新本文件。

## 根目錄（`D:\Project\PDFPrinter\`）

- `.gitignore`：Git 忽略規則（忽略 `bin/`、`obj/`、`.vs/`、`/tools/vendor/`、`/spike/out/`、`*.user`）。
- `project-structure.md`：整體專案檔案架構與功能說明文件（本檔）。

## 設計與計畫文件（`docs/`）

- `docs/superpowers/specs/2026-10-21-pdf-saver-design.md`：PDF-Saver 設計規格書（rev3），涵蓋系統架構、安全邊界、Ghostscript 參數、Profile 模型、安裝提權模型、錯誤處理與 Spike 驗證項目。
- `docs/superpowers/plans/2026-10-28-spike-validation-plan.md`：Spike 驗證計畫（Plan 1），定義 Spike A/B/C/D 的執行步驟、`SpikeRunner` 測試工具實作與決策閘門。
