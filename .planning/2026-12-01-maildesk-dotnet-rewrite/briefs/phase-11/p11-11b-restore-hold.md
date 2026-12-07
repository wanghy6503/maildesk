# P11-11b 還原後的暫停（Effort：max）

先讀 `common.md`。規格：14.8 第 5 ～ 9 點、14.4（需要處理中心的項目只需提供資料，見第 5 點）、10.3（規則的「新到達」）、6.9 ～ 6.12（操作的執行）、7.9（草稿上傳）、8.5 ～ 8.9（提交、寄件副本、本機排程）、4.7（同步執行者與帳號狀態）、11.14、11.15（智慧整理、MCP）。決策：ADR-0021 第 6 點。

另一個任務（P11-11a）同時實作備份檔與還原管線。你們之間的介面由 Main 寫好：

- `src/MailDesk.Core/Restore/RestoreHold.cs`：`IRestoreHold`、`RestoreHoldState`、`RestoreOrigin`、`BackupScope`——只使用、不修改（需要改時在回報中提出）。
- `src/MailDesk.Infrastructure/Restore/RestoredDatabasePreparation.cs`：**由你實作 `Apply` 的本體**（簽章不變），還原管線在還原的資料庫移轉到目前版本之後、任何執行個體開啟之前呼叫一次。

## 目標

1. **移轉 `0022_restore_hold.sql`**（你擁有；`0021` 若不在基準中，建立佔位檔）：暫停的狀態、還原的來源、還原與解除的時間；一列（設定檔層級）。
2. **`RestoredDatabasePreparation.Apply`**：同一個交易中寫入暫停與來源；把未完成的寄送（排程中、待送出、提交中）改為需要處理，原因是新的 `SubmissionAttentionReason.Restored`（**允許**在 `src/MailDesk.Core/Sending/SubmissionModel.cs` 加入這個值，並補上各處的在地化說明與允許的動作），取消它們的本機排程；結果待確認的維持原狀。提交狀態機的規則若不允許這些轉換，以「還原」為明確的事件加入狀態機與它的測試。
3. **`IRestoreHold` 的實作**：啟動時從資料庫讀出，不是由還原建立的設定檔回傳 `RestoreHoldState.NotRestored`；`ReleaseAsync` 經寫入者保存解除時間後通知訂閱者。
4. **閘門**（14.8 第 5 點）：在每個遠端副作用的入口檢查 `IsHeld`，暫停時不開始工作，解除時開始：
   - 同步：`IMailSyncService.StartAccountAsync` 在暫停時不啟動執行者，帳號狀態顯示「還原後暫停」（在帳號狀態的模型中加入對應的值與在地化文字）；解除時啟動所有啟用的帳號。
   - 郵件操作的伺服器回寫、草稿上傳、寄件副本、寄送工作者的提交、規則的執行、智慧整理、MCP 伺服器的啟動。
   - 規則的「新到達」：解除之後，只有在解除時間之後才到達的郵件算新到達。
   - 稍後處理與提醒（純本機）照常。
   **允許**在上述元件中做檢查閘門所需的最小修改（建構函式多一個 `IRestoreHold` 參數，或在啟動處檢查）；每一處都要有測試，並在回報中逐一列出修改的檔案與原因。
5. **還原核對**（14.8 第 6、7 點）：設定中心的頁面（分類「資料與維護」，識別碼 `restoreReview`、順序 300）：還原的來源；待寄逐筆（開啟、刪除、恢復寄送：回到待送出或重新選擇延後寄送的時間——沿用待寄匣既有的動作）；未完成的郵件操作：全部捨棄（預設；本機的顯示回到伺服器的狀態，沿用操作日誌既有的捨棄方式）或保留到恢復時執行；「恢復同步與遠端寫入」按鈕（確認對話框說明不能再回到暫停）。沒有暫停時頁面只顯示「這個設定檔不是由備份還原的」或「已於 … 恢復」。另外提供給需要處理中心使用的資料（目前是否暫停、待核對的待寄數），之後的任務會接上。
6. 在你的範圍內提供 `Add…()` 註冊方法；需要 Main 接到桌面程式的地方在回報中列出。

## 你擁有的範圍

- `src/MailDesk.Infrastructure/Storage/Migrations/0022_restore_hold.sql`（以實際的移轉目錄為準）與必要的佔位檔
- `src/MailDesk.Infrastructure/Restore/`（含 `RestoredDatabasePreparation.cs` 的本體）
- `src/MailDesk.Presentation/Restore/`、`src/MailDesk.Desktop/Restore/`（新增）
- 第 2、4 點允許的最小修改
- 測試：`tests/MailDesk.Infrastructure.Tests/Restore`、`tests/MailDesk.Core.Tests` 中提交狀態機的測試、`tests/MailDesk.Presentation.Tests/Restore`、`tests/MailDesk.Integration.Tests/Restore`

## 驗收條件

1. `Apply` 的測試：各狀態的寄送轉換正確、排程被取消、結果待確認不變、暫停與來源寫入；交易失敗時沒有任何改變。
2. 每個閘門各有測試：暫停時不開始、解除後開始。
3. 規則：解除前到達的郵件在解除後不被規則處理；解除後到達的會。
4. 整合測試（Dovecot 加行程內的 SMTP 伺服器）：一個含待執行的郵件操作（搬移、旗標）、待上傳的草稿、待寄（待送出與排程中）的資料庫經 `Apply` 後啟動同步、操作的執行、寄送與規則：一段時間（例如兩輪同步的時間）之後伺服器上的郵件與旗標沒有任何變化、SMTP 收到 0 封；解除且選擇「全部捨棄」後，郵件操作不執行、待寄仍維持需要處理，SMTP 仍是 0 封，直到逐筆恢復其中一封，SMTP 才收到恰好那一封。
5. 重新啟動（重新建立服務）後暫停仍然存在；解除後不能再回到暫停。
6. 頁面的 ViewModel 測試：待寄逐筆的動作、捨棄與保留的選擇、恢復的確認。
7. Build、Format、架構測試，以及你修改到的每個專案的測試全部通過（修改了共用的核心元件，Infrastructure 與 Integration 中相關的命名空間要完整跑）。
