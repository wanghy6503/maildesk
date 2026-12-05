# P06-08 活動與需要處理（建議 Effort：high）

先讀 `briefs/phase-06/common.md`（共同規則與 Wave 3 的分工）、`briefs/phase-06/w2-wave1-api.md` 與 `briefs/phase-06/w3-wave2-api.md`，再讀本說明。

## 目標

讓使用者看到還沒送到伺服器的變更與失敗的操作，並能重試或放棄：規格 6.15 第 11 ～ 14 點、6.11 第 2 點的介面部分（重試、放棄、顯示郵件）、2.8 的狀態列與需要處理，以及計畫的「離線佇列指示、行內通知」。Core 的契約 `IOperationActivity`（`src/MailDesk.Core/Operations/OperationActivity.cs`）由 Main 定義，你在 Infrastructure 實作它、在介面使用它。

## 範圍（只修改這些）

- **Infrastructure**：`IOperationActivity` 的實作（建議新檔 `src/MailDesk.Infrastructure/Storage/Operations/OperationActivity.cs`）；需要新的讀取時擴充 `IOperationReader` 與 `StorageOperationReader`（例如受影響的討論串、以討論串找失敗的批次）；在 `MailOperationsServiceCollectionExtensions.AddMailOperations()` 加入你的註冊（只加，不改既有的註冊）。重試與放棄以 `OperationLog.RetryBatch`、`AbandonBatch` 在互動優先級、來源是本機操作的寫入交易中執行（這樣同步執行者會被喚醒）。
- **Presentation**：新目錄 `src/MailDesk.Presentation/Activity/`（活動明細、需要處理的登記、狀態列的等待送出、待同步圖示的延遲、閱讀區的行內通知）；`Status/AccountStatusText.cs` 與 `Status/SyncStatusViewModel.cs`（停用帳號的分類、狀態列的文字）；`Mailbox/ThreadRowViewModel.cs` 與閱讀區標頭的 ViewModel（待同步圖示）。介面文字放在新的 `ActivityStrings*.resx`。不新增命令。
- **Desktop 與 DesignSystem**：活動明細的介面（先讀 `DesignSystem/Feedback/ActivityPanel`、`ShellStatusBar`、`AttentionBadge`，沿用而不是另做一套）、閱讀窗格的行內通知、接線。
- **測試**：`tests/MailDesk.Infrastructure.Tests/Storage/Operations/` 的新檔、`tests/MailDesk.Integration.Tests/Operations/` 的新檔、`tests/MailDesk.Presentation.Tests`、需要時 `tests/MailDesk.DesignSystem.Tests`。

## 要點

1. **`IOperationActivity` 的實作**：依契約的文件註解。`ActivityBatch` 是一個批次在一個帳號的一列（跨帳號的批次每個帳號一列）；`State` 在該帳號有失敗的操作時是失敗；`LastError` 取該帳號這些操作中最近的錯誤（失敗的原因，或 `RecordError` 記下的、沒有送出的原因）；`CanRetry` 依 `OperationLog` 既有的重試條件（資料夾、目的地、標籤都還在、不是伺服器不支援），不要另寫一份規則——需要時把判斷抽成兩邊共用的方法（最小修改，回報中說明）；`Threads` 是這些操作的目標郵件所屬的討論串。`Changed`：訂閱 `IChangeSetFeed`，動到郵件的提交（操作的建立、狀態轉換、繫結都會重算目標郵件）與重試、放棄之後引發；不需要在介面執行緒上引發。
2. **活動明細**（6.15 第 13 點）：依帳號列出未結束與失敗的批次：動作（`ActivityBatch.Action` 對應到文字，`MailActionKind` 的每個值與 `EmptyFolder` 都要有，不認得的用一般的說法）、討論串數、建立時間、狀態、最後一次的錯誤（`ActivityError.Reason` 對應到文字：`MailErrorReason` 的值沿用既有的錯誤文字，操作特有的原因——資料夾被重建、結果不明而且資料夾被重建、資料夾唯讀、空間不足、伺服器不支援、資料夾不存在——各有說明）；失敗的提供**重試**（`CanRetry` 為假時停用並說明原因）、**放棄**與**顯示郵件**（選取受影響的討論串；它們可能不在目前的檢視中，選一個可靠的作法並在回報中說明，例如切到該帳號的所有郵件檢視並選取）。從狀態列打開（2.8：點擊展開活動明細），全程可用鍵盤操作，開關與內容的改變可被螢幕閱讀程式取得。
3. **需要處理**（6.15 第 14 點、6.11 第 2 點）：每個失敗的批次一個項目，以 `AttentionService` 登記（來源例如 `operations`、項目識別碼以批次識別碼組成），失敗解除（重試成功、放棄）時移除；標題列的數量因此包含它們。打開需要處理的入口時要能到達這些批次的重試與放棄（先讀 `AttentionService`、`AttentionBadge` 現在怎麼被打開與列出項目）。
4. **閱讀區的行內通知**（6.15 第 14 點）：閱讀區顯示的討論串有失敗的操作時（`GetFailedBatchesAsync(thread)`），在閱讀區上方以行內通知說明動作與原因，提供重試與放棄；顯示的討論串改變或失敗解除時更新。主視窗與獨立閱讀視窗都要有（若獨立閱讀視窗的結構讓這件事超出合理範圍，回報中說明並只做主視窗）。
5. **狀態列**（6.15 第 12 點）：帳號有未結束的操作、而且不是同步中或已同步時，顯示「N 個變更等待送出」（`CountUnfinishedAsync`；多個帳號時合計，或依 `StatusBarService` 的「顯示最重要的一項」決定，回報中說明）；點擊展開活動明細。帳號回到同步中或已同步、或操作都送出之後消失。
6. **待同步的標示**（6.15 第 11 點）：清單列與閱讀區的標頭，在操作建立 3 秒後仍未結束時顯示待同步的圖示；說明文字是「這個變更還沒有送到伺服器」加上帳號的狀態。清單列已有 `ThreadSummary.IsPendingSync`（依投影在讀取時計算）；3 秒的延遲在介面計算（例如清單的 ViewModel 以討論串記下第一次看到待同步的時間，以注入的 `TimeProvider` 排定 3 秒後再判斷），列被重建時不重新計時；要以假的時間來源測試。
7. **停用的帳號**（Wave 3 開始前定案）：停用是使用者的選擇，不是需要處理的問題。資料夾窗格的帳號狀態圖示不再把已停用顯示為警告（改為中性的「已停用」圖示或不顯示狀態圖示，選一種並說明），狀態列與標題列的需要處理都不計入停用的帳號。修改點在 Phase 4 的 `AccountStatusText` 的分類；依它的既有測試調整並補上新的測試。
8. **離線與恢復**（計畫的驗收）：帳號離線時新的操作排入日誌（P06-02、P06-04 已做到），你的部分是讓使用者看得到：狀態列的等待送出、待同步圖示、活動明細中等待中的批次與它最後一次沒有送出的原因；恢復後操作自動送出、這些標示消失。

## 驗收條件

1. Infrastructure 測試：`GetBatchesAsync`（未結束與失敗、跨帳號的批次每個帳號一列、完成與取消的不在其中、`LastError` 來自失敗與 `RecordError`、`CanRetry` 在資料夾不存在與不支援時為假、`Threads`）、`GetFailedBatchesAsync(thread)`、`CountUnfinishedAsync`、`RetryAsync` 與 `AbandonAsync` 的效果（投影回到已確認狀態、相依的一起取消）、`Changed` 的引發。
2. **對 Dovecot 的整合測試**（`SyncHarness` 的 `FaultProxy`）：以代理切斷連線後建立的操作排入佇列（等待中、帳號離線、`CountUnfinishedAsync` 為 1），送出途中被切斷的操作記下最後一次的錯誤而嘗試次數不變；恢復連線後自動送出並完成、伺服器上的結果正確。失敗的操作（例如目的資料夾在伺服器上被刪除）在 `GetBatchesAsync` 中是失敗、`CanRetry` 為假；可以重試的失敗經 `RetryAsync` 之後完成；`AbandonAsync` 之後投影回到已確認狀態。
3. **失敗操作顯示原因與合法動作**：Presentation 測試涵蓋活動明細的分組、文字（每個動作與原因）、重試的停用與原因、放棄、顯示郵件；需要處理的登記與移除；閱讀區的行內通知（出現、動作、討論串改變與失敗解除時消失）；狀態列的等待送出（出現與消失的條件）；待同步圖示的 3 秒延遲（假的時間來源）；停用帳號的狀態圖示與需要處理的計數。全程可用鍵盤操作。
4. `Build,Format`、架構測試、`MailDesk.Infrastructure.Tests` 的 `Storage`、`MailDesk.Presentation.Tests`、`MailDesk.Integration.Tests` 的 `Operations` 全部通過。
5. 回報中列出整合後要寫的桌面端對端情境（例如以代理離線執行封存、狀態列與待同步圖示出現、恢復後消失；讓操作失敗、從需要處理重試與放棄）。

## 注意

- 不碰資料夾管理（P06-07）、IMAP 與執行者；`OperationLog` 只在要點 1 允許的範圍內修改。
- 清單列既有的 `IsPendingSync` 由讀取端計算，不要改成在介面自行查詢日誌。
- 待同步與需要處理的文字要能被螢幕閱讀程式取得（圖示要有自動化名稱）。
