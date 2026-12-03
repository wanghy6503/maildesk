# P05-06 側欄與清單接線（建議 Effort：high）

先讀 `briefs/phase-05/common.md`（共同規則），再讀本說明。Wave 1 的 API 摘要在 `briefs/phase-05/w2-wave1-api.md`。

## 目標

實作規格 5.19：接上真實帳號之後，資料夾窗格的帳號節點顯示同步狀態與可以執行的動作、帳號可以收合、狀態列顯示同步的摘要、清單在沒有帳號、初次同步、離線時有正確的空狀態，Gmail 的「重要郵件」不再以空的標籤出現；同步造成的變動即時出現在資料夾窗格與清單。

## 範圍（只修改這些）

- `src/MailDesk.Presentation/Mailbox/`（`FolderTreeViewModel`、`ThreadListViewModel` 與相關的節點、資源檔）、`src/MailDesk.Presentation/Status/`（新：帳號狀態的呈現模型，把 `AccountStatusProjection` 的結果轉成文字與命令）。
- `src/MailDesk.Desktop/Views/FolderPaneView.*`、`ListPaneView.*`，以及狀態列所在的外殼檔案中與同步摘要直接相關的部分（回報中列出改了哪些）。
- Gmail「重要郵件」的辨識：以最小的修改放在資料夾的分類或讀取資料夾樹的位置（`src/MailDesk.Infrastructure/Protocols/Imap/FolderClassifier*` 或 `src/MailDesk.Infrastructure/Storage/Reading/` 中產生資料夾樹的類別），附測試；回報中說明選擇的位置與原因。
- 對應的測試資料夾：`tests/MailDesk.Presentation.Tests/Mailbox/`、`Status/`、`tests/MailDesk.Infrastructure.Tests/` 的相關類別、`tests/MailDesk.E2E.Tests/` 的新檔案。

## 契約（使用，不修改）

- `IMailSyncService`（`Statuses`、`StatusOf`、`Subscribe`、`SyncNow`、`Retry`）與 `AccountSyncStatus`（`Core/Sync/AccountSyncStatus.cs`）。
- `AccountStatusProjection.Project(AccountSyncStatus) → AccountStatusView`（`MessageKey` 是 `AccountStatus_<狀態>[_<原因>]` 形式的資源鍵；`Actions` 是可以執行的 `AccountAction`）。所有可能的資源鍵都要在你的資源檔中有台灣繁體中文與英文的文字；以測試列舉 `AccountSyncState` 與 `MailErrorReason` 的所有組合，確認每個鍵都存在。
- 帳號的動作：`Retry`、`SyncNow` 直接呼叫 `IMailSyncService`；`SignInAgain`、`Reconfigure`、`Enable`、`ViewCertificate`、`ShowHelp` 在本 Phase 以命令表示並在回報中列出（重新授權與重新設定的介面屬於設定中心，第 14 章；`Enable` 呼叫 `IAccountUseCases.SetEnabledAsync`）。
- `IMailboxDirectory`、`IThreadListSource`（既有的資料夾樹與清單）、`ThreadRowText`（參與者摘要與時間格式，第 2 章）。

## 驗收條件

1. ViewModel 測試：帳號節點依 `AccountSyncStatus` 的變化更新圖示種類、說明與動作（以假的 `IMailSyncService` 發布每一種狀態）；收合狀態保存到設定並在重新建立後還原；狀態列的摘要（同步中與進度、離線、需要處理、全部已同步時不顯示）；清單的四種空狀態依「是否有帳號、帳號是否在初次同步、是否離線、檢視是否為空」決定；所有文字來自資源檔。
2. 參與者摘要：帳號自己的位址依該帳號的位址（與已知的寄件身分）判斷為「我」，有 ViewModel 或規則測試（既有的 `ThreadRowText` 測試若已涵蓋就補上缺的情形）。
3. Gmail「重要郵件」：在 `[Gmail]`（或 `[Google Mail]`）之下沒有特殊用途屬性的唯一信箱不出現在資料夾窗格；其他使用者標籤與一般帳號不受影響；有測試。
4. 即時：整合或組成測試證明，同步寫入新郵件之後，資料夾窗格的計數與清單在去抖動的時間內更新（沿用 Phase 3 的 `MailboxStorageCompositionTests` 的做法，或 Dovecot 上的同步整合測試）。
5. 端對端測試：以合成資料的設定檔啟動，帳號節點顯示狀態（合成帳號沒有連線設定，應顯示「需要設定」與它的動作），清單正常；以乾淨的設定檔啟動顯示沒有帳號的空狀態。截圖（受測視窗自己的畫面）兩種主題各一張，路徑寫在回報中。
6. `Build,Format`、架構測試、Presentation 與相關的 Infrastructure 測試通過。

## 注意

- P05-05 已在資料夾窗格底部與空狀態加入「新增帳號」；保留它們。
- 同步狀態的通知可能來自背景執行緒；更新介面集合前回到介面執行緒（沿用既有的 `SynchronizationContext` 做法）。
- 不碰閱讀窗格（P05-07 同時在做）。
