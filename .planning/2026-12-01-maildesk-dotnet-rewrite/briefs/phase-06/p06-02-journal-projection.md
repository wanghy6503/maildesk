# P06-02 意圖日誌與投影（建議 Effort：max）

先讀 `briefs/phase-06/common.md`（共同規則），再讀本說明。

## 目標

實作規格 6.2、6.3、6.11 第 3 ～ 5 點、6.12 第 1 ～ 4 點與 6.16：操作日誌的儲存、已確認狀態加未結束操作的投影、操作的狀態轉換（Wave 2 的執行者、復原與活動明細都經由你的 API），以及 `IMailOperations` 的實作（讀取作用對象的事實 → 策略 → 在一個交易中寫入批次與投影）。

## 範圍（只修改這些）

- `src/MailDesk.Infrastructure/Storage/Operations/`（新）：日誌的寫入與讀取、投影的套用規則、作用對象的事實讀取、`IMailOperations` 的實作與 `Add…()` 註冊方法。
- `src/MailDesk.Infrastructure/Storage/Mail/`：`MailRules` 與 `MailStore.Recompute` 改以有效副本與有效標籤計算（規格 6.3 第 1、2 點；成員關係仍然只由 `MailRules.AddMemberships` 計算，`PlacementFacts` 需要帶世代與 UID 才能比對目標）；孤兒的清除略過有未結束操作的郵件（6.3 第 5 點）；`RemovePlacementsOutsideEpoch` 與 `DeleteCollection` 在同一個交易中把相關的操作改為失敗（6.11 第 4 點）。其他寫入方法不改。
- `src/MailDesk.Infrastructure/Storage/Reading/StorageThreadReader.cs` 與 `Storage/Lists/` 的讀取端：郵件位置、是否在垃圾郵件、是否只在垃圾郵件或垃圾桶依投影；清單列的 `IsPendingSync`、`NeedsAttention` 依 6.3 第 6 點在讀取時計算（鍵集查詢仍然不得有暫存排序，`ThreadListQueryPlanTests` 要繼續通過）。
- `src/MailDesk.Infrastructure/Storage/Maintenance/StorageMaintenance.cs`：每小時刪除結束超過 24 小時的完成與取消的操作、沒有操作的批次（6.16 第 1 點）。
- `src/MailDesk.Infrastructure/Storage/MailboxStorageServiceCollectionExtensions.cs` 中加入你的註冊（只加必要的行，回報中列出）。
- 對應的測試：`tests/MailDesk.Infrastructure.Tests/Storage/Operations/`（新檔案；`OperationSchemaTests.cs` 是契約，不改）與既有 Storage 測試的必要修改。

## 契約（使用，不修改）

- `src/MailDesk.Core/Operations/` 的型別：`OperationPlan`、`PlannedOperation`、`OperationTarget`、`CopyRef`（`ConfirmedCopy`、`PendingCopy`、`PlannedCopy`）、各種 `OperationIntent`、`ThreadFacts`、`MessageFacts`、`CopyFacts`、`AccountFacts`、`MailAction`、`IMailActionPlanner`、`IMailOperations`、`OperationOutcome`、`OperationSource`。
- `0004_operations.sql` 的三張表與檢查條件。
- 寫入者、交易參與者與變更集（規格 3.11、3.12）：投影的重算沿用 `MailStore` 作為交易參與者的機制，每個被動到的郵件與討論串在一個交易中只重算一次。

## 要做的事

1. **提交**：`IMailOperations.PerformAsync` 在一個互動優先級的寫入請求中：讀取作用對象的事實（討論串的每封郵件、有效副本含待定副本、有效標籤；帳號的事實，`canOperate` 是啟用而且不是範例資料）→ 呼叫 `IMailActionPlanner.Plan` → 寫入批次、操作與目標（`PlannedCopy` 換成同一個交易中剛建立的操作識別碼，`depends_on` 依 6.2 第 1 點）→ 讓目標郵件重算 → 變更集的來源是本機操作。事實的讀取與寫入在同一個交易中，所以策略看到的就是寫入時的狀態。已不存在的討論串略過。結果是 `OperationOutcome`；`CanUndo` 在使用者的批次、有操作、而且不是永久刪除與清空資料夾時為真。
2. **投影**（6.3）：套用規則寫成只依輸入計算的函式，以單元測試逐條固定；重算時對每封郵件載入以它為目標的未結束操作（等待中、送出中、等待目的地），依操作識別碼的順序套用。
3. **狀態轉換的 API**（Wave 2 的執行者使用；名稱可以自訂，但要涵蓋下列能力並在回報中列出簽章）：依帳號取得可以執行的操作（6.9 第 2 點的條件：等待中且到了重試時間、相依已完成、目標郵件沒有更早的未結束或失敗的操作）；改為送出中並寫入核對資料；記錄複製退回路徑的進度；完成設定旗標與設定標籤（同一個交易中寫入已確認的旗標或標籤指派與每個目標的結果）；搬移在伺服器完成（移除來源的已確認副本、改為等待目的地）；繫結（每封郵件在目的地的副本、操作完成、把相依操作的目標與世代填上）；完成永久刪除與清空資料夾（移除目標副本）；記錄一次失敗的嘗試與下次嘗試的時間；改為失敗（錯誤的類別、原因、伺服器回應碼）；重試與放棄一個批次（6.11 第 2 點，世代不同時的重新尋找目標）；取消一個操作並一起取消相依於它的（6.11 第 3 點、6.13 第 4 點）。每個轉換都在一個交易中完成並讓目標郵件重算。
4. **讀取 API**：一個批次的操作與目標（復原用）、依帳號列出未結束與失敗的批次（活動明細與需要處理用）、帳號未結束操作的數量（狀態列用）。
5. **世代重設與刪除集合**（6.11 第 4 點）；**孤兒的清除**略過有未結束操作的郵件；**保留期限**的清除（相依關係是串聯刪除，所以只清除沒有未結束或失敗的操作相依於它的操作）。注意 schema 的檢查條件讓「集合仍被未結束的操作使用時刪除集合」失敗：刪除集合的寫入路徑一定要先把那些操作改為失敗（`OperationSchemaTests` 固定了這個行為）。

## 驗收條件

1. 投影的單元測試：6.3 第 1 點的每一條（含目標副本已不存在時沒有效果、待定副本的旗標等於移除時的值、Gmail 每封郵件一份有效副本），以及只有待定副本的郵件不是孤兒。
2. **過時的同步結果不覆蓋待辦意圖**：建立「設為已讀」之後，同步以舊的旗標（未讀）寫入同一份副本，投影仍是已讀；操作完成後投影等於已確認狀態。
3. **M07**：離線的「設為已讀」之後，同步寫入其他用戶端加上的星號與去掉的已讀，投影是「已讀＋星號」（保留本機意圖、不覆寫整組旗標）；操作完成後已確認狀態是「已讀＋星號」。
4. **D19 的隨機操作測試**：在 `MailStorePropertyTests` 的做法上加入建立操作、狀態轉換（完成、失敗、取消、繫結）與同步寫入的交錯；每一步比對旗標、討論串的彙總、成員關係與計數等於從頭計算的結果（至少 200 個種子）。
5. 狀態轉換的測試：每一種轉換的已確認狀態與投影；相依操作的取消；同一封郵件的順序；世代重設與刪除集合讓相關操作失敗；D18、D20、D21、D22 各有測試；移除帳號刪除它的操作而不影響其他帳號的操作（在 Integration 的 `Accounts/AccountRemovalTests` 逐表比對的清單加入三張操作的資料表，回報中列出這個修改）。
6. 讀取端：`IsPendingSync`、`NeedsAttention`、郵件位置依投影；清單查詢的計畫測試仍然通過；`MailboxStorageCompositionTests` 的做法證明提交之後清單與資料夾窗格在去抖動的時間內反映投影（移除的原因是本機操作）。
7. `IMailOperations` 以假的策略測試：事實的讀取（待定副本、有效標籤、帳號事實）、計畫寫入（`PlannedCopy` 的換算）、`OperationOutcome`、取消時不寫入。
8. 效能：一萬封的合成資料上，一次封存 50 個討論串的提交（含重算）在 100 毫秒內；記錄量測的數字（明確執行的測試即可）。
9. `Build,Format`、架構測試、Infrastructure 的 Storage 測試全部通過。

## 注意

- 現有的 `ThreadSummary.IsPendingSync` 與 `NeedsAttention` 一律為否；改為依 6.3 第 6 點計算。
- 投影的重算可能讓一個交易中被動到的郵件變多（例如清空資料夾），不要在迴圈中逐封查詢。
- 不實作任何 IMAP 命令，也不改同步執行者；執行者在 Wave 2（P06-04）使用你的 API。
