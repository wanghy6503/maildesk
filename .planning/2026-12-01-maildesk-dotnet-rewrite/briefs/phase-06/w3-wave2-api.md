# Phase 6 Wave 2 的 API 摘要與 Wave 3 開始前的修改（Wave 3 必讀）

Wave 2 已整合到 `feat/maildesk-rewrite`（P06-05 `145eea3`、P06-04 `20f54f9`、P06-06 `b63368f`、`5a0b2d8`）。之後 Main 在 Wave 3 開始前做了兩個修改（見最後一節）。本文件只摘要 Wave 3 會用到的部分；細節以程式碼的文件註解為準。

## P06-04 IMAP 回寫（`Infrastructure/Protocols/Imap`、`Infrastructure/Sync`）

- **寫入命令**在 `ImapSession.Write.cs`：`SelectAsync`（讀寫開啟；伺服器回應唯讀時以沒有權限失敗）、單一旗標或標籤的 `UID STORE`、`UID MOVE`、`UID COPY`、`UID EXPUNGE <uids>`、只給沒有 UIDPLUS 的清空資料夾用的 `ExpungeAllAsync`、核對用的 `UID SEARCH`。缺少能力（`ServerCapabilities.Move`、`UidPlus`）時送出前就擲出。新的寫入命令沿用同樣的結構：MailKit 的錯誤經 `ImapErrorClassifier` 轉成 `MailError`（寫入回應碼 `[TRYCREATE]`、`[NONEXISTENT]` → 資料夾不存在，`[NOPERM]`、`[OVERQUOTA]`）。
- **執行者**（`AccountSyncActor.Operations.cs`）：訂閱 `IChangeSetFeed`，來源是本機操作、動到這個帳號的郵件的提交就在下一個步驟之間執行操作；也在建立命令連線、退避到期、繫結之後、延後的操作所需的資料夾列出之後執行。操作一律在**命令連線**上以 SELECT 開啟資料夾執行（`OpenForWritingAsync` 記下這條連線開啟的資料夾、世代與讀寫方式；之後的同步步驟照常以 EXAMINE 開啟）。命令經 `OperationCommandAsync` 送出（處理連線與錯誤分類）。`RunOperationsAsync` 在執行者迴圈的每個步驟之間呼叫，資料夾還沒列出時不執行。
- **失敗政策**：`OperationFailurePolicy.Decide(MailError, attempts)` → `LeavePending`（網路、驗證、暫時無法服務：帳號離線，操作留著）、`RetryWithBackoff`（伺服器錯誤，3 次）、`RetryOnNewConnection`（協定錯誤，1 次）、`Fail`（資料夾不存在並排定列出資料夾、沒有權限、空間不足、世代不同、不支援）。
- **Gmail**：`GmailLabel.StoreValue(path, inbox)`；收件匣是 `\Inbox`，其他標籤以路徑表示。標籤選擇器只提供一般標籤（重要郵件在資料夾窗格與選擇器中都不顯示，寄件備份與草稿有角色），所以不需要 `\Important`、`\Sent`、`\Draft` 的對應（Wave 3 開始前定案）。
- **測試環境**：`tests/MailDesk.Integration.Tests/Sync/SyncHarness`（Dovecot、`FaultProxy` 可以中斷連線與隱藏能力、`Commands()` 取得客戶端送出的命令、`AssertBareExpunges()`、`AssertConsistentAsync()`）、`Operations/OperationFixtures`（以日誌建立意圖、`WaitForOperationAsync`）、`Operations/ImapWriteReplayTests`（重播伺服器回覆，測 Gmail 與 Dovecot 產生不了的回應）。

## P06-05 復原（`Infrastructure/Storage/Operations`）

- `UndoHistory : IUndoHistory`（單一實例，`AddMailOperations()` 註冊）；`UndoPlan` 是反向操作的純函式。資料夾與標籤管理、清空資料夾、永久刪除不進復原堆疊；全部標為已讀可以復原（它是一般的標為已讀批次，`IUndoHistory.Push(MailActionKind.MarkRead, outcome)`）。
- 原本的標籤可能已被刪除：復原時先過濾掉已不存在的集合，所以刪除標籤不必為了復原而被禁止。

## P06-06 操作介面（`Presentation/Operations`、`Desktop/Operations`）

- `MailOperationService`：`RunAsync(action, threads, ct)` 執行、確認永久刪除、`Push` 到復原堆疊並以短暫通知回報（`Completed` 事件）；`UndoLatestAsync`、`UndoAsync(batch)`。新的郵件操作入口（例如全部標為已讀、清空）完成後的回饋要沿用同樣的文字規則與通知。
- 可用性：`MailCommandAvailability`（沒有可以操作的帳號、帳號停用、`MailActionAvailability` 的七種原因；命令列、選單、快速動作、命令面板同一個原因）。
- 選擇器：`MovePickerViewModel`（`Open(threads)`、`SearchText`、`Items`、`HighlightedIndex`、`ChooseHighlighted()`、`Choose(target)`；候選由 `MoveTargets` 依帳號產生）與 `LabelPickerViewModel`（三態以顯示名稱比對）。兩者都是 `OverlayViewModel`，由 `IOverlayPresenter` 顯示（`Desktop/Operations/MovePickerView`、`LabelPickerView`、`MailOperationsShell`）。P06-06 的任務說明要求結構上讓「建立並移動／套用」列可以加入而不必重寫，實際預留到什麼程度先讀程式碼確認。
- 右鍵選單：`MailMenus`（清單）；資料夾窗格目前只有拖放（`MailDropTargets`、`FolderPaneView.xaml.cs`），沒有右鍵選單。
- 確認對話框：`ConfirmationService` 與 `IConfirmationPresenter`（`Presentation/Feedback`；主視窗與獨立閱讀視窗都實作）；預設按鈕是取消、按鈕文字說明結果。
- 回饋：`ToastService`（短暫通知，可帶一個動作）、`AttentionService`（標題列的需要處理數量，以來源與項目識別碼登記）、`StatusBarService`（狀態列與活動面板的工作）、`IAnnouncer`（朗讀）。
- 端對端：`tests/MailDesk.E2E.Tests` 的 `OperationJourneyTests`、`OperationKeyboardTests`（只用 UI Automation，以 IMAP 查 Dovecot 斷言）。

## Wave 3 開始前 Main 的修改

1. **搬移的繫結改以目標為鍵**（`2572b59`）：`OperationLog.BindMove(t, id, IReadOnlyDictionary<MessageId, IReadOnlyList<BoundCopy>> arrived)` 收每封目標郵件在目的地的新副本，依來源 UID 與目的地 UID 的順序配對給目標（`OperationLog.PairMoved`），傳回繫結的目標數；同一封郵件的多份副本各自繫結、復原各自移回。一個以待定副本為目標的目標指那個搬移為該郵件產生的每一份副本，繫結時展開（`BindDependents`）。
2. **只記錄錯誤、不增加次數**：`OperationLog.RecordError(t, id, OperationFailure)` 只寫入最後一次的錯誤（類別、原因、回應碼），嘗試次數、下次嘗試的時間與狀態都不變；執行者在 `LeavePending`（網路、驗證、暫時無法服務）時呼叫它，所以等待中的操作也有「為什麼還沒送出」可以顯示。
3. **活動明細的契約**：`src/MailDesk.Core/Operations/OperationActivity.cs` 的 `IOperationActivity`（`GetBatchesAsync`、`GetFailedBatchesAsync(thread)`、`CountUnfinishedAsync(account)`、`RetryAsync(batch)`、`AbandonAsync(batch)`、`Changed`）、`ActivityBatch`、`ActivityBatchState`、`ActivityError`。P06-08 在 Infrastructure 實作（可以使用 `IOperationReader` 與 `OperationLog.RetryBatch`、`AbandonBatch`）。
