# P06-05 復原（建議 Effort：high）

先讀 `briefs/phase-06/common.md`（共同規則與 Wave 2 的分工）與 `briefs/phase-06/w2-wave1-api.md`（Wave 1 的公開 API，特別是 P06-02 的狀態轉換與讀取），再讀本說明。

## 目標

實作規格 6.13（第 1 ～ 8 點）：`src/MailDesk.Core/Operations/MailOperationServices.cs` 中由 Main 定義的 `IUndoHistory`（復原堆疊），以及復原一個批次時的取消與反向操作。介面（短暫通知的「復原」按鈕、`edit.undo` 命令、復原之後的說明）由同時進行的 P06-06 以 `IUndoHistory` 實作，你不碰介面；反向操作送往伺服器由 P06-04 的執行者照一般操作處理，你不碰 IMAP。

## 範圍（只修改這些）

- `src/MailDesk.Infrastructure/Storage/Operations/` 的新檔案：`IUndoHistory` 的實作（堆疊與復原的交易）、反向操作的計算。反向操作的計算儘量寫成只依輸入計算的純函式，以表格化測試鎖定。
- `MailOperationsServiceCollectionExtensions.AddMailOperations()`：加入 `IUndoHistory` 的單一實例註冊（這個方法中你只加這一項）。
- 只在必要時：`OperationLog` 加一個在寫入交易中讀出整個批次的方法（例如 `ReadBatch(IWriteTransaction, long)`，沿用 `OperationRows` 的欄位與對應）。這是你唯一可以修改的 Wave 1 程式碼；其他需要的查詢寫在你自己的檔案中。
- 測試：`tests/MailDesk.Infrastructure.Tests/Storage/Operations/` 的新檔案。

## 要點

1. **在交易中決定**：批次的狀態在執行者手上會繼續改變（送出、完成、失敗），所以復原要在寫入交易中重新讀出批次的每個操作與目標，依那時的狀態決定，不要用交易之外讀到的 `IOperationReader.GetBatchAsync` 結果做決定。寫入請求是 `WritePriority.Interactive`、`ChangeOrigin.LocalAction`；反向操作的批次以 `OperationLog.CreateBatch(..., OperationSource.Undo)` 建立，`action` 沿用原批次的動作名稱（介面以來源分辨它是復原）。
2. **每個操作由後往前**（6.13 第 4 點）：
   - 等待中：`OperationLog.Cancel`（相依於它的操作一起取消），不建立反向操作。
   - 完成：針對結果是已套用的目標建立反向操作。
   - 送出中、等待目的地：建立相依於它的反向操作（目標是它產生的待定副本，`PendingCopy`）；它繫結時由 `BindMove` 填上世代與 UID、它失敗或被取消時反向操作由日誌一起取消。只有搬移會停在這兩個狀態；永久刪除與清空資料夾的批次本來就不能復原。
   - 失敗：先取消（放棄）它，再針對已套用的目標建立反向操作。
   - 取消：沒有事。
3. **反向操作**（6.13 第 5 點）：
   - 設定旗標：原本的值與目標值不同的目標（`LoggedTarget.Previous`），在同一份副本上設回原本的值。
   - 設定標籤：原本的值與目標值不同的郵件，在所有郵件的同一份副本上設回原本的值。
   - 搬移：每封郵件在目的地繫結的副本（`LoggedTarget.Bound`）移回原本的資料夾（原操作的 `Folder`）。同一封郵件有多份副本從不同資料夾搬出時，各自回到自己的資料夾——原批次每個來源資料夾是一個操作，所以逐操作反向就成立。
   - 使用標籤的帳號從垃圾桶或垃圾郵件移回所有郵件後，補上記錄的原本標籤（`LoggedTarget.PreviousLabels`）：設定標籤的操作，目標是同一個反向批次中移回操作產生的待定副本（`PlannedCopy`），所以相依於移回。寫入同一批次中的相依關係照 `MailOperations` 的作法（依寫入順序把 `PlannedCopy` 的索引換成操作識別碼）。
   - 反向操作也必須滿足 `OperationPlan` 與日誌的不變條件（同一操作的目標來源相同、目標是待定副本時要給 `dependsOn`），所以依資料夾、世代、意圖與產生者分組，作法參考 `MailActionPlanner` 的分組鍵。
4. **略過與計數**（6.13 第 6 點）：反向操作的目標副本在建立時已不在有效副本中（之後被移走或刪除），該目標略過，不寫入；`UndoOutcome.NotRestored` 是因此沒有還原的郵件數（同一封郵件只算一次）。有效副本以投影判斷（`OperationProjectionReader` 或同等的讀取），不要只看已確認的副本：待定副本也是有效副本。
5. **堆疊**（6.13 第 1 ～ 3 點）：最多 50 個項目，超過時捨棄最舊的；`Push` 只在 `OperationOutcome.CanUndo` 為真而且有批次時加入（自動標已讀、復原、永久刪除、清空資料夾的結果 `CanUndo` 都是假）；`UndoLatestAsync` 復原最上面的；`UndoAsync(batch)` 復原指定的並從堆疊中移除，不在堆疊中時傳回 `null`。項目在開始寫入之前就從堆疊移除；寫入失敗擲出例外、不放回。加入與移除之後引發 `Changed`。可以從任何執行緒呼叫：用鎖保護堆疊，寫入交易不要在鎖內等待。
6. **帳號被移除**（6.13 第 8 點）：移除帳號時它的操作被刪除（批次仍可能有其他帳號的操作）。項目只剩被移除帳號的操作時要從堆疊移除，`CanUndo` 隨之更新：可以在帳號移除時主動清理（例如訂閱 `IChangeSetFeed`，先確認變更集是否帶有帳號移除的資訊），或在復原時發現批次已沒有操作就丟棄該項目、繼續處理下一個。不論哪一種，`CanUndo` 為真時 `edit.undo` 不能「什麼都沒做」，在回報中說明你的選擇。
7. **日誌**（`[LoggerMessage]`）：復原的批次、取消的操作數、反向操作數、略過的郵件數；不記錄位址與主旨。

## 驗收條件

1. 反向操作的計算以表格化測試鎖定 6.13 第 4、5 點的每一個組合（操作種類 × 狀態，含目標部分已套用、部分略過或失敗）。
2. **搬移的復原**把每份副本送回原本的資料夾：同一封郵件從收件匣與另一個資料夾搬到垃圾桶，復原後兩份各自回到原處；使用標籤的帳號從垃圾桶移回所有郵件後補上原本的標籤，標籤操作相依於移回。
3. **還沒送出的操作**復原時被取消，日誌中沒有任何反向操作，投影立即回到原狀（清單與閱讀區讀到的旗標、成員關係與計數）。
4. **送出中與等待目的地**：建立相依的反向操作；之後以 `OperationLog` 的狀態轉換模擬執行者（`MoveLeftSource`、`BindMove`）時，反向操作得到繫結的世代與 UID；原操作改為失敗時反向操作一起取消。
5. **部分失敗之後的復原**：失敗的操作被放棄，只有已套用的目標得到反向操作。
6. **略過**：目標之後被移走或刪除時，`NotRestored` 計數正確，日誌中沒有指向不存在副本的反向操作。
7. **自動標已讀不進入復原堆疊**：`OperationSource.Automatic` 經過 `IMailOperations.PerformAsync` 得到的結果被 `Push` 拒絕；`OperationSource.Undo` 的結果也是。
8. 堆疊：第 51 個項目捨棄最舊的；復原不在最上面的批次後，其他項目的順序不變；`Changed` 在加入與移除時各引發一次；帳號移除之後的行為符合要點 6。
9. 一個隨機操作測試：隨機的動作、復原與模擬執行者的狀態轉換之後，日誌的不變條件（D18 ～ D22）都成立，被復原而且沒有略過的郵件，投影回到動作之前的旗標、成員關係與標籤。
10. `Build,Format`、架構測試、Infrastructure 的 `Storage` 命名空間全部通過。

## 注意

- 本 Wave 同時有 P06-04（IMAP 回寫）與 P06-06（操作介面）。P06-06 依 `IUndoHistory` 的文件註解使用它，所以實作要符合介面上寫的語意；認為契約需要改時在回報中提出，不要自行修改 `MailOperationServices.cs`。
- 復原不需要連線：反向操作和一般操作一樣寫入日誌，離線時排隊。
- 不提供重做（6.13 第 2 點）。
