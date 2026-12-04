# Phase 6 Wave 1 的 API 摘要（Wave 2 必讀）

Wave 1 的兩個項目已整合到 `feat/maildesk-rewrite`（P06-03 `bc00a29`、P06-02 `b25be26`）。本文件只摘要 Wave 2 會用到的公開 API 與使用時的注意事項；細節以程式碼的文件註解為準。

## P06-03 動作策略（`src/MailDesk.Core/Operations`）

- `MailActionPlanner : IMailActionPlanner`：策略表的實作，無狀態，由 `AddMailOperations()` 以單一實例註冊。前置條件：`accounts` 要含每個討論串所屬帳號的事實；寄件備份與草稿作為搬移或拖放的目的地擲出 `ArgumentException`（介面不提供它們）。
- `MailActionPlanner.ResolveKind(action, view, account) → MailActionKind?`（Main 整合時加入）：「從這個檢視移除」與拖放轉成的實際動作、垃圾桶檢視中的刪除轉成永久刪除；介面以它決定短暫通知的文字與是否需要永久刪除的確認。
- `MailActionAvailability.Evaluate(kind, view, accounts) → MailActionUnavailableReason?`：只看檢視與作用對象所屬帳號的可用性（`AlreadyInArchiveView`、`AlreadyInJunkView`、`OnlyInTrashOrJunkView`、`DraftsView`、`NoRemoveInView`、`NoLabelAccount`、`MultipleAccounts`）。**不含**「有沒有可以操作的帳號」，那一條仍由命令系統的 `IsMailOperation` 判斷。檢查順序：檢視的條件 → 是否有標籤帳號 → 是否跨帳號。
- `MailActionAvailability.DropAction(destination, usesLabels) → MailActionKind?`：拖曳游標顯示的動作；寄件備份與草稿為 `null`（不接受）。星號檢視不是集合，由呼叫端直接送 `Star`；跨帳號檢視與目前的檢視不接受拖放，由呼叫端判斷。
- `MailViewPlacements.Of(view, account) → MailViewPlacement?`：檢視相對於帳號的位置（Gmail 的收件匣是標籤、所有郵件是角色為封存的資料夾）；`null` 表示檢視的集合不屬於這個帳號。
- `toggleStar` 送 `Star` 或 `Unstar` 由介面依 2.6 決定；策略收到 `Star` 時已有星號的討論串是「沒有需要變更」。
- `MailActionUnavailableReason` 與 `SkipReason` 只是列舉，台灣繁體中文與英文的文字由介面加進資源檔。

## P06-02 日誌與投影（`src/MailDesk.Infrastructure/Storage/Operations`）

### 入口（介面使用）

- `IMailOperations.PerformAsync(action, view, threads, source, ct) → OperationOutcome`：一個互動優先級的寫入請求，事實的讀取、策略與寫入在同一個交易中；完成時清單與資料夾窗格已能讀到投影（去抖動之後），移除的原因是 `RemovalReason.LocalAction`。
- `OperationOutcome`：`Batch`（沒有操作時為 `null`）、`Changed`、`Unchanged`、`Skipped`（討論串與 `SkipReason`）、`CanUndo`（使用者的批次、有操作、不含永久刪除與清空資料夾）、`Action`（實際執行的動作，帳號之間不一致時為 `null`）。批次的 `action` 欄位寫入實際動作的名稱。
- 清單列的 `ThreadSummary.IsPendingSync`、`NeedsAttention` 已依投影在讀取時計算；閱讀區的 `Locations`、`HasJunkPlacement`、`OnlyInJunkOrTrash` 依投影。

### 寫入與狀態轉換（執行者使用；`OperationLog`，單一實例）

每個方法都在呼叫端的寫入交易（`IStorageWriter.ExecuteAsync` 傳入的 `IWriteTransaction`）中執行，受影響的郵件在提交前重算；不屬於狀態轉換規則的呼叫擲出 `InvalidOperationException`。

| 方法 | 用途 |
|------|------|
| `ReadSending(t, account)` | 送出中的操作；重新啟動或斷線後**先**核對它們 |
| `ReadRunnable(t, account)` | 現在可以執行的操作（等待中且到了重試時間、相依已完成、目標郵件沒有更早的未結束或失敗操作），依建立順序；**每執行一個就重新取得** |
| `Read(t, id)` | 一個操作與目標（`LoggedOperation`、`LoggedTarget`） |
| `BeginSending(t, id, destinationUidNext)` | 非冪等命令送出前改為送出中；搬移一定要給目的地的 UIDNEXT，其他種類不給 |
| `RecordProgress(t, id, MoveProgress.Copied/Marked)` | 沒有 MOVE 時複製退回路徑的進度 |
| `Complete(t, id, outcomes?)` | 完成設定旗標、設定標籤、永久刪除、清空資料夾：寫入已確認狀態與目標結果。`outcomes` 的鍵是 `LoggedTarget.Id`，沒列出的視為已套用；設定旗標不需要先 `BeginSending` |
| `MoveLeftSource(t, id, outcomes?)` | 搬移在伺服器完成：改為等待目的地。**來源的已確認副本保留到繫結**（規格 6.10 第 5 點，Wave 1 整合時定案） |
| `BindMove(t, id, bound)` | 繫結：`bound` 是每封郵件在目的地的副本（`BoundCopy(Epoch, Uid)`，同一個世代）；移除來源副本、記下繫結、完成、填上相依操作的世代與 UID；沒出現的郵件結果為略過，相依操作中指向它的目標移除 |
| `RecordAttempt(t, id, nextAttemptAt, OperationFailure)` | 一次失敗的嘗試，狀態不變（送出中的仍要先核對） |
| `Fail(t, id, OperationFailure)` | 改為失敗並取消相依者 |
| `Cancel(t, id)` | 取消它與相依者（復原等待中的操作、放棄） |
| `RetryBatch(t, batch)`、`AbandonBatch(t, batch)` | 需要處理的重試（世代不同時在新世代以郵件重新尋找目標）與放棄 |
| `CreateBatch`、`Append(t, batch, PlannedOperation, dependsOn)` | 寫入批次與操作；目標是待定副本時一定要給 `dependsOn`。復原的反向操作以來源 `OperationSource.Undo` 寫入 |

- `OperationFailure(Category, Reason, Code)`：`OperationFailure.Of(MailError)`；分類中沒有的原因在 `OperationReasons`（`FolderRecreated`、`UnknownResultAfterFolderRecreated`、`FolderReadOnly`、`OverQuota`、`NotSupported`）。
- 世代重設與刪除集合的交易已把相關操作改為失敗；背景維護每小時刪除結束超過 24 小時的完成與取消的操作。

### 讀取（`IOperationReader`，Infrastructure）

- `GetBatchAsync(batch)`：批次的操作與目標（`Previous`、`PreviousLabels`、`Outcome`、`Bound`），復原用。
- `GetOpenBatchesAsync(account)`：帳號未結束與失敗的批次（跨帳號的批次在每個帳號各出現一次），活動明細與需要處理用。
- `CountUnfinishedAsync(account)`：狀態列的「N 個變更等待送出」。

## Wave 2 的契約（Main，12-05 定義）

- **復原**：`Core/Operations/MailOperationServices.cs` 的 `IUndoHistory`（`CanUndo`、`Changed`、`Push(requested, outcome)`、`UndoLatestAsync`、`UndoAsync(batch)`）、`UndoEntry`、`UndoOutcome`。P06-05 在 Infrastructure 實作並在 `AddMailOperations()` 註冊；P06-06 的短暫通知與 `edit.undo` 只依介面使用。復原在寫入交易中依批次當時的狀態決定，所以介面不需要讀取批次。
- **活動明細與需要處理的服務**（讀取未結束與失敗的批次、重試、放棄、未結束的操作數）：Wave 2 沒有使用者，延到 Wave 3 撰寫 P06-08 的任務說明時定義，那時可以依 P06-04 實際的失敗原因決定哪些失敗提供重試（6.11 第 2 點）。
- **執行者的喚醒**：操作寫入後如何喚醒該帳號的執行者由 P06-04 決定（訂閱來源是本機操作的變更集，或新增通知）。
