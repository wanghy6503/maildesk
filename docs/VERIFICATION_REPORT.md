# R1 驗證報告

本文件記錄 MailDesk R1（Phase 1 ～ 12）的最終驗證：環境、自動化檢查的結果、高風險情境與使用者旅程的對照、效能、無障礙、安全、安裝與升級的證據，以及功能矩陣的逐項稽核。每個未驗證的項目都寫明原因與後續作法。

> 草稿（2026-12-08）：Phase 12 的任務整合完成後，以完整檢查的結果填入。

## 1. 結論

（完整檢查後填入）

## 2. 驗證環境

| 項目 | 內容 |
|------|------|
| 作業系統 | Windows 11 Pro 26300（x64） |
| 硬體 | Intel Core i7-11800H、64 GB 記憶體、單一螢幕 3456×2160、175% 縮放 |
| .NET SDK | 11.0.100（`global.json` 釘選，測試平台 Microsoft.Testing.Platform） |
| 瀏覽器元件 | WebView2 Evergreen Runtime 158.0.4370.61 |
| 網頁資產 | Node 24.22.1、npm 11.19.1 |
| 測試伺服器 | Docker 29.10.1 上的 Dovecot（Integration 與端對端）、行程內的 SMTP 伺服器、本機假的 AI 端點 |
| 真實帳號 | Gmail 驗證設定檔（存放庫外）；R1 的走查只做唯讀的同步與核對 |

## 3. 自動化檢查

（`pwsh scripts/check.ps1 -Check Build,Format,Test,Web,Integration,E2E,Perf` 的結果）

## 4. 高風險情境

逐項的測試名稱與證據在 [測試與驗證](TESTING.md) 的「高風險情境對照表」；這裡記錄 R1 完整檢查時的結果與未驗證的部分。

（完整檢查後填入）

## 5. 使用者旅程

| 旅程 | 例行的端對端測試 | 純鍵盤的端對端測試（明確執行） | 結果 |
|------|------------------|--------------------------------|------|
| J01 每日收信與整理 | `ReadingJourneyTests`、`OperationJourneyTests`、`ActivityJourneyTests` | `KeyboardJourneyTests.Daily_reading_…`；`OperationKeyboardTests`、`ShellKeyboardTests` | |
| J02 跨帳號批次處理 | `OperationJourneyTests` | `KeyboardJourneyTests.Batch_selection_…` | |
| J03 搜尋、閱讀與返回 | `SearchJourneyTests.J03_a_saved_search_…` | `SearchJourneyTests.J03_by_keyboard_…` | |
| J04 撰寫、保存與送出 | `ComposeJourneyTests`、`SendJourneyTests`、`DraftCrashRecoveryJourneyTests` | `KeyboardJourneyTests.Composing_…`；`ComposeJourneyTests.C03` | |
| J05 寄送異常與核對 | `OutboxJourneyTests`、`AttentionCenterJourneyTests` | `KeyboardJourneyTests.A_failed_send_…` | |
| J06 閱讀與 AI 輔助 | `AiAssistantJourneyTests` | `KeyboardJourneyTests.The_reading_assistant_…` | |
| J07 新增帳號與修復連線 | `AccountWizardTests`、`FolderPaneStatusTests` | `KeyboardJourneyTests.A_new_account_…` | |
| J08 備份與還原 | （Integration 的 `Restore/RestoreTwiceDovecotTests`；Phase 11 在真實設定檔上的走查） | `KeyboardJourneyTests.A_backup_is_made_…` | |

## 6. 效能

（P12-01 的工具在沒有其他負載時的最終數字）

## 7. 無障礙與在地化

**無障礙**（WebView 的 `Accessibility/*`，行程內、視窗在畫面之外且在作業系統層級停用，不取得前景）：

- 自動化樹的稽核涵蓋主視窗（單選與多選）、快速設定、快捷鍵速查、設定中心每一頁與視窗本身（含「關於」的更新區塊）、規則、寄件身分、AI 管理、需要處理中心、帳號精靈、上傳目的地、撰寫視窗、獨立閱讀視窗、還原確認、選擇寄送時間、稍後處理與提醒的時間選擇器：**零違規**（沒有名稱的互動控制項、念出資料物件型別的名稱、沒有對應模式的自訂控制項、控制項檢視中的裝飾元素、Tab 無法到達或沒有焦點框）。修正前的違規約 130 筆，全部修正。
- 已知的五個缺口（命令選擇區項目的名稱與叫用、收件者欄位的文字輸入、標題列按鈕的名稱、閱讀助手的區塊、設定中心深連結的選取）都已修正並有測試。
- 只以顏色表達的狀態加上圖示、文字或指示條（搜尋條件無效、狀態標籤、建立列的鍵盤反白、命令選擇區不可用的命令）。
- 高對比以注入的來源切換測試（`HighContrastTests`），焦點框在淺色、深色與高對比下的對比（`FocusRingTests`）。Windows 的「文字大小」不影響本程式；應用程式的字級偏好最大 1.5 倍時設定中心每一頁仍可操作。
- 產品缺陷修正：短暫通知（含送出前的倒數）原本不在 F6 的區域循環中，只能以滑鼠取消或立即寄出。
- 尚未納入稽核的畫面：移動與標籤選擇器、資料夾名稱等小對話框、聯絡人、詢問信箱、待寄匣、信內尋找列、每日簡報、AI 提案、信箱存取視窗、附件預覽、原始郵件、帳號精靈的 OAuth 步驟（後續工作）。

**在地化**：（P12-03 的結果）

## 8. 安全

細節在 [R1 安全檢視](notes/security-review-r1.md) 與 [信任邊界](THREAT_BOUNDARIES.md)。

- 閱讀器與輔助視窗、編輯器與橋接、OAuth 與機密、AI、MCP、啟動路由、檔案與路徑、更新八個面逐項檢視：**沒有高風險的發現**。
- 修正的發現（都有回歸測試，F2 以實際執行發行指令稿驗證）：
  - `mailto:` 網址之後的參數一律拒絕（避免未跳脫引號夾帶 `--profile` 把設定檔指到遠端分享資料夾）；
  - 更新來源只接受 https 網址或絕對路徑的目錄（發行指令稿與執行時的 `UpdateFeed.Accept` 各檢查一次）；
  - 單一執行個體的轉送管道忽略含 `null` 的訊息；
  - 匯出與另存的預設檔名移除雙向格式字元。
- 不修改、記為剩餘風險：封裝框架的記錄檔不受 `--profile` 隔離（只有初始化訊息）；MCP 標準輸入輸出模式的連接埠可能被同一台電腦的其他 Windows 使用者先佔用；惡意的備份檔可以預先設定 AI 端點與規則（還原後的暫停擋下副作用）；更新套件與執行檔未簽章。
- 相依套件弱點掃描：NuGet 的 23 個專案（含遞移相依）與網頁資產的 21 個正式相依都沒有已知的弱點；隨附的 OpenCC 原生程式庫不在掃描範圍，發行前另外查核上游的安全公告。

## 9. 安裝、升級與解除安裝

依 [ADR-0022](adr/0022-packaging-installation-and-updates.md)：Velopack 每使用者安裝、套件識別碼 `MailDesk.App`（安裝根目錄與設定檔目錄分開）、自足式 win-x64 發行。

| 項目 | 方法 | 結果 |
|------|------|------|
| 可攜版的升級與 schema 移轉 | `scripts/Test-PortableUpdate.ps1`（在獨立的 worktree 執行）：0.1.0 建立資料 → `Update.exe apply` 套用 0.1.1 的完整套件 → 0.1.1 開啟 | 資料庫 v22 → v23、建立的資料保留、移轉前備份 `mail-v22-*.db` 存在；前後比對解除安裝登錄與開始功能表沒有變化 |
| 無法降級 | 同一個指令稿把資料庫版本調到比程式新再開啟 | 結束代碼 1、資料庫的雜湊不變、日誌說明原因；有人操作時以對話框說明可以安裝較新的版本或以備份還原 |
| 不依賴開發機的隱含套件 | `scripts/Test-NativeDependencies.ps1`；以 27 個最小環境變數（PATH 只有 Windows 目錄，沒有 .NET、NuGet、MSBuild 的變數）啟動自足式發行物 | 每個原生匯入都是 Windows 11 的系統元件、API set 或隨產品附帶；程式持續執行並建立資料庫，載入的 219 個模組都在發行目錄或 Windows 目錄內，日誌沒有錯誤 |
| 啟動前置檢查 | `StartupCheckTests`（瀏覽器元件、SQLite、設定檔位於安裝根目錄之內） | 通過 |
| 解除安裝的清除 | `UninstallCleanupTests`（以測試的登錄根位置：三項註冊移除、設定檔目錄不動） | 通過 |
| 更新檢查不帶識別 | `UpdateFeedRequestTests`（本機假伺服器記錄實際請求）、`UpdateFeedSourceTests` | 通過；安裝過的應用程式另外帶產品名稱與目前版本，不是識別碼 |
| 安裝程式的安裝、升級與解除安裝 | `scripts/Test-SetupInstall.ps1 -Confirm` | **待使用者在場或乾淨環境**：會在這台電腦建立開始功能表與解除安裝的項目（視同系統設定） |
| 乾淨的 Windows 環境 | — | **待環境**：這台電腦沒有 Windows 沙箱，啟用屬於系統設定 |

## 10. 功能矩陣稽核

逐項核對 [功能取捨矩陣](FEATURE_MATRIX.md) 第 1 節（R1 範圍）的 43 項：狀態欄與交接、測試、實際的介面是否一致。結論分三種：**完成**、**完成，部分待在場或待環境**（功能已實作並有自動化證據，只有需要真實環境的驗證未做）、**修正矩陣**（狀態欄與實際不符，已更正）。

| 項目 | 結論 | 說明 |
|------|------|------|
| F01、F03、F05、F06、F09、F12、F13、F15 ～ F17、F20、F25、F26、F28、F30 ～ F42 | 完成 | 交接與測試一致 |
| F02 | 完成，部分待環境 | Gmail 與通用 IMAP／SMTP 以測試伺服器與真實 Gmail 驗證；Microsoft 帳號待環境（需要 Microsoft 的應用程式識別碼與帳號） |
| F04 | 修正矩陣 | 狀態欄寫「逐封操作在 Phase 6」，Phase 6 已完成（F06、F07、F30）→ 改為完成 |
| F07 | 完成 | 真實 Gmail 只驗證標籤的加上與去掉，封存與垃圾桶以重播與 Dovecot 驗證（R1 的真實帳號只做唯讀） |
| F08 | 修正矩陣 | 狀態欄寫「真實 Gmail 的寄送待環境驗證」，但 2026-12-07 已以真實 Gmail 寄給帳號自己驗證（M12）→ 改為已驗證 |
| F10 | 完成，部分待在場 | 真實的注音、倉頡輸入與從 Excel 實際複製貼上待使用者在場；模擬的組字與剪貼簿樣本已驗證 |
| F11、F14 | 完成 | |
| F18 | 完成，部分待在場 | J03 的純鍵盤路徑（明確執行）待使用者在場 |
| F19 | 完成，部分待在場 | 系統列印對話框待使用者在場 |
| F21 | 完成 | 高對比與字級的無障礙驗收見第 7 節 |
| F22 | 完成，部分待在場 | J01 ～ J08 的純鍵盤端對端測試（明確執行）待使用者在場 |
| F23 | 完成，部分待環境 | 混合 DPI 的兩台螢幕待環境（這台電腦只有一台螢幕） |
| F24 | 完成，部分待在場 | 真正的系統通知、系統匣外觀、預設郵件程式與開機啟動的實機註冊待使用者在場。「檔案拖放」：撰寫視窗的附件拖放已完成（F12）；把檔案拖到主視窗開新郵件不是 Legacy 在 Windows 上的行為，不做 |
| F27 | 完成，部分待環境 | Claude（Anthropic）的真實端點待有金鑰時驗證 |
| F29 | 完成，部分待在場 | 真實設定檔還原後的重新登入與恢復核對待使用者在場 |
| F43 | 完成，部分待在場或待環境 | 見第 9 節：可攜版升級、降級的拒絕、原生相依與最小環境啟動已驗證；安裝程式的安裝、升級、解除安裝與乾淨環境待使用者在場或乾淨環境 |

## 11. 未驗證的項目與後續作法

（彙整）
