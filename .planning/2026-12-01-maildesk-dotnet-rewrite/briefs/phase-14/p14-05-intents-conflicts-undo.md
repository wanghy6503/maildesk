# P14-05 編輯的意圖、寫回、衝突與復原（Effort：max）

先讀 `briefs/phase-14/common.md`。

## 目標

把 P14-03 的編輯引擎接到 Phase 13 的意圖佇列：實作 `ICalendarEditing` 與 `ICalendarUndo`，加入建立、編輯、刪除、分割、復原五種意圖的投影與送出，以三種結果（已套用、早已套用、已分歧）處理衝突，並為邀請的寄送（P14-07）留下在確認的交易中記錄邀請的接點。這是 Phase 14 資料正確性的核心：錯誤會覆寫他人的修改、遺失之後的發生或重複寫入。

## 規格

第 18.7、18.8（送出的部分）、18.9、18.10、18.11、18.16、18.17；17.7 第 4 點（同步的時機）、17.8 第 1、5 點、17.11、17.12；ADR-0025 第 1 ～ 5、9、10、12 點。

## 基準中已有的實際介面

- **引擎**（P14-03，已合併）：`src/MailDesk.Infrastructure/Calendar/Editing/` 的 `CalendarEventEditor`（`Read`、`Create`、`Update`、`Delete`、`Split`、`Restore`）、`CalendarApplyResult`／`CalendarApplyStatus`、`CalendarEditContext`、`CalendarEventUpdate`、`CalendarEventSnapshot`、`CalendarSplitResult`。啟動訊息會附上 P14-03 回報的介面摘要。
- **Phase 13 的寫入**：`src/MailDesk.Infrastructure/Calendar/Writes/`（`CalendarWriteService`、`CalendarChangeSender`、`CalendarIntentEdits`、`CalendarIntentPayload`）、`Storage/CalendarStore.Changes.cs`、`Storage/CalendarStore.Resources.cs`（`WriteServerResourcesAsync` 在意圖等待時以伺服器的新版本取代原文與 ETag 再重新投影）、`Storage/CalendarResourceContent.cs`（`Project`）、移轉 `src/MailDesk.Infrastructure/Storage/Migrations/0024_calendars.sql`。
- **已知的問題（你要修）**：`CalendarIntentEdits.Apply` 對任何非空的原文都當成回覆；`CalendarChangeSender.SendOneAsync` 以 `ETag` 是否為空區分「加入」與「回覆」；`CalendarWriteService.GetProblemsAsync` 把不是 `add` 的都報成 `WriteBackAnswer`；`Project` 與送出都把每一列當成邀請形狀的內容解析。改成**依種類明確分派**（18.10 第 1 點），Phase 13 的 `add`、`answer` 行為不變（既有的測試照樣通過）。
- `ChangeColumns` 沒有讀出 `base_etag`；送出用的是資源目前的 ETag。編輯的衝突不能只靠 412：一律經過引擎的三種結果（同步先取回他人修改時也要發現）。

## 獨佔的範圍

- `src/MailDesk.Infrastructure/Calendar/Writes/`、`Storage/`、`Sync/CalendarSyncService.cs` 中與送出相關的部分、`Calendar/Editing/` 之外的新檔案（例如 `Calendar/Editing/Service/` 或 `Calendar/Writes/` 下的新類別）。
- 移轉 **`0025_calendar_editing.sql`**（18.17：`calendar_change` 的種類與原因的檢查——SQLite 不能修改檢查條件，要重建資料表並保留資料與索引；分割的步驟、相關的資源；`calendar_resource` 的本機已刪除標示；`calendar_invitation` 資料表）。`StorageSchemaTests` 的資料表清單、移轉的測試一併更新。
- 登錄：`src/MailDesk.Infrastructure/Calendar/Sync/CalendarSyncServiceCollectionExtensions.cs`（或新的擴充方法）。Main 接到桌面程式。
- Presentation：`src/MailDesk.Presentation/Attention/CalendarWriteAttentionSource.cs`（新的種類與「已分歧」的說明與「以我的修改覆寫」動作）與它的資源字串。
- `tests/MailDesk.Architecture.Tests/SideEffectRules.cs`：加入 `ICalendarEditing`、`ICalendarUndo` 與新的寫入方法。
- 測試：`tests/MailDesk.Infrastructure.Tests/Calendar/`（`Writes/`、`Storage/`、`Editing/` 下的服務測試）、`tests/MailDesk.Integration.Tests/Calendar/`（對 Radicale）、`tests/MailDesk.Presentation.Tests/Attention/`。
- 不改引擎（P14-03 的檔案）的行為——發現問題時在回報中提出，必要時做最小修改並醒目標示；不改介面的編輯器與檢視（P14-02、P14-04）；不做邀請的內容與寄送（P14-07），只留下接點。

## 要做的事

1. **移轉 `0025`** 與儲存：五種意圖的新增（一個交易中更新本機的顯示並新增意圖，17.8 第 1 點）；分割建立新資源的列（等待建立，網址以亂數產生）；刪除的投影（本機已刪除、沒有事件元件、同步取回的新版本不讓它重新出現，18.10 第 5 點）；已分歧的意圖不投影；`base_etag` 讀出（診斷用）。
2. **依種類區分的意圖內容**（JSON）：建立（資源名稱、`UID`、原文）、編輯（`UID`、目標、範圍、看到的值、改成的值、建立時的「現在」、強制）、刪除（`UID`、目標、範圍、看到的值、「現在」）、分割（同編輯，加上新的 `UID` 與新資源的名稱）、復原（每個資源的預期與目標的快照、重新建立時的網址）。欄位值的序列化要能完整往返（時間的三種形式、時區、來賓、提醒、規則）。
3. **送出**（18.10 第 3、4、6 點）：建立以 `If-None-Match: *`（412 時讀回確認是不是同一個事件，沿用 Phase 13 的做法）；編輯與截止以 `If-Match`，內容由引擎在目前保存的原文上產生——**早已套用時不送出、直接確認**、**已分歧時列入需要處理**（原因 `diverged`，記下欄位）；刪除以 `If-Match`、404 視為成功；412 時讀回、更新原文、重新套用一次；分割依步驟（先建立剩下的部分，成功後在同一個交易中記錄步驟；第一步放棄時新資源刪除、不做第二步）；403 與被拒絕的內容回到伺服器的版本並列入需要處理。同一個資源有意圖留到下一輪時之後的也留下，分割涉及的兩個資源都適用。
4. **`ICalendarEditing` 的實作**：`LoadAsync`（引擎的 `Read` 加上資源、行事曆、能力描述的上限與代寄、尚未同步）、`GetWritableCalendarsAsync`、`GetDefaultCalendarAsync`（記住上次成功建立事件的行事曆，存在設定中）、`CreateAsync`、`UpdateAsync`、`DeleteAsync`（檢查同步是否開啟、行事曆是否可寫入、角色與範圍；把引擎的結果對應到 `CalendarEditOutcome`；在本機的顯示上先以引擎判斷：本機的顯示已不是看到的值時回 `EventNotFound`）、`OverwriteAsync`（已分歧的意圖帶上強制再送）。成功排入時加入復原堆疊並傳回 `UndoEntry`。
5. **`ICalendarUndo` 的實作**（18.11）：快照、復原與重做的意圖、50 個項目、新的動作清空重做、`Changed`。
6. **邀請的接點**（給 P14-07）：在 Infrastructure 定義 `ICalendarInvitationPlanner`（在確認寫入的那個交易中被呼叫，輸入是行事曆、意圖的種類、寫入之前與之後的原文、`ChangedFields`、範圍與目標；輸出是要記錄的邀請列）與預設不記錄任何邀請的實作；確認時在同一個交易中寫入 `calendar_invitation`（18.14 第 4 點）。早已套用的確認不呼叫它。
7. 接線：還原後的暫停期間不送出（17.11 第 3 點）；帳號移除、關閉同步時刪除意圖與邀請的記錄（外鍵或既有的刪除路徑）；有意圖時叫醒同步（`ICalendarSyncTrigger.ChangesQueued`）。

## 驗收條件

- 純邏輯（Infrastructure）：每種意圖的投影（含刪除的投影與同步取回新版本時不重新出現）；**同步先取回他人修改同一個欄位的新版本時，沒有任何 PUT 送出、意圖是已分歧**；他人修改其他欄位時寫入保留他人的修改；寫入成功但讀不回來、下一輪同步取得新版本時是早已套用（不送出、序號不再遞增、不記錄邀請）；412 之後重新套用；分割的步驟（第一步失敗時不截止、第一步成功後當機再啟動從第二步繼續）；403 時回到伺服器的版本；復原與重做的快照比較與序號；`OverwriteAsync`；Phase 13 的 `add` 與 `answer` 既有的測試全部通過。
- 移轉：既有資料（`add`、`answer` 的意圖）在 `0025` 之後保留；架構與儲存的結構測試。
- 對 Radicale（Integration）：建立、修改（三種範圍）、刪除（三種範圍）、分割、復原與重做之後，伺服器的內容與本機一致；另一個用戶端（測試直接對 Radicale 寫入）先修改同一個欄位時不覆寫、修改其他欄位時兩邊都保留。
- 需要處理中心顯示新的種類與「已分歧」，「以我的修改覆寫」與「放棄」可以使用（Presentation 測試）。
- 架構測試（含副作用規則）、`check.ps1 -Check Build,Format`；Integration 只跑行事曆的命名空間。
