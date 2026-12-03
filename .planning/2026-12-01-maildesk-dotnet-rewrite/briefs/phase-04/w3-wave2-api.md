# Wave 3 共同附錄：已整合的 Wave 2 API

P04-06 同步執行者已整合到 `feat/maildesk-rewrite`。下列型別可以直接使用；細節以原始碼與文件註解為準。Wave 1 與 P04-05、07、08 的 API 見 `w2-wave1-api.md`。

## 帳號同步的狀態與控制（Core，`src/MailDesk.Core/Sync/AccountSyncStatus.cs`）

- `AccountSyncState`：`Disabled`、`NeedsSetup`、`NeedsReauthorization`、`NeedsAttention`、`Connecting`、`Syncing`、`Synced`、`Offline`（4.7 第 5 點）。
- `AccountSyncStatus`（只在記憶體中，每次改變發布新的快照）：`Account`、`State`、`Activity`（`SyncActivity`：`Kind`、`Pass`、`Folder`、`Step`、`Processed`、`EstimatedTotal`；只在 `Syncing` 時有值）、`LastFullRoundCompletedAt`、`Error`（`MailError`：`Reason`、`Category`、`Diagnostic`；憑證不受信任時 `Certificate` 是 `ServerCertificateInfo`）、`NextAttemptAt`（離線時下一次自動重試的時間）、`FailingFolders`（正在退避的資料夾；資料夾的錯誤不改變帳號狀態）。
- `IMailSyncService`（所有方法可以從任何執行緒呼叫）：
  - `Statuses`、`StatusOf(account)`（監督者不知道這個帳號時是 `null`）、`Subscribe(Action<AccountSyncStatus>)`（處理常式在執行者的執行緒上呼叫，必須立即返回；釋放傳回值取消訂閱）。
  - `StartAccountAsync(account)`：新增或啟用帳號後；已在執行時不做任何事。
  - `StopAccountAsync(account, AccountStopReason.Disabled | Removed)`：停用或移除前；完成時已沒有任何連線，已排入寫入者的寫入已完成。`Removed` 之後不再發布該帳號的狀態。
  - `SyncNow(account)`（立即同步，並重試所有正在退避的資料夾）、`Retry(account)`（立即重試；也離開需要處理）、`SettingsChanged(account)`（修改設定、重新登入、放行憑證之後：重新讀取設定並重新連線；也離開需要設定、需要重新授權）、`SystemResumed()`。
- `Synced` 只在沒有到期的同步工作時發布：回補還沒完成時不會出現。

## 監督者與註冊（Infrastructure，`src/MailDesk.Infrastructure/Sync/`）

- `services.AddMailSync()`：註冊 `MailSyncSupervisor`（也是 `IMailSyncService`，並登錄為 `IHostedService`：主機啟動時為每個 `account.enabled` 的帳號啟動執行者）、`AddMailProtocols()`、以 TryAdd 註冊 `IAccountSettingsStore`（`AccountSettingsStore`）、`INetworkAvailability`（`SystemNetworkAvailability`）、`IImapSessionFactory`（`ImapSessionFactory`）、`MailSyncDependencies`。容器中必須另有 `AddMailboxStorage`、`IMailCredentialSource`（`AddOAuth`）與它需要的機密儲存、日誌；**資料庫必須在啟動主機之前移轉**。
- 不使用主機時（例如命令列診斷），可以直接呼叫 `MailSyncSupervisor.StartAsync`／`StopAsync`，或以 `new AccountSyncActor(account, dependencies, publish)` 建立單一帳號的執行者並呼叫 `RunAsync(stopToken)`。
- 測試接縫：`IImapSessionFactory.ConnectAsync(settings, ImapConnectionPurpose.Command | Idle | Download, ct)`；`INetworkAvailability`（`IsAvailable`、`Subscribe`）；`MailSyncDependencies.Random`（退避的亂數）；所有計時都取自 `MailSyncDependencies.Time`。

## 下載連線的入口（給 P04-09）

- `MailSyncSupervisor.RunDownloadAsync<T>(AccountId, DownloadPriority, Func<ImapSession, CancellationToken, Task<T>> work, CancellationToken)`：
  - `DownloadPriority.Interactive`（使用者開啟討論串的內文與內嵌部分，或開啟、儲存、匯出的附件與原始內容）優先於 `Prefetch`；同一優先級依排入的順序。
  - 在下載連線上執行；連線需要時建立，閒置 5 分鐘關閉。伺服器以連線數上限拒絕時，改在命令連線上、同步的步驟之間執行（呼叫端不需要處理）。
  - 工作內：`session.ExamineAsync(path)` 開啟資料夾（資料夾不存在時 `MailErrorReason.FolderMissing`）→ **比對回傳的 `UidValidity` 與副本的世代**，不同時這份副本不能用 → `session.DownloadAsync(uid, partSpecifier, destination, progress, ct)`（`partSpecifier` 空字串為完整原始內容；寫入伺服器傳回的原始位元組，尚未解除傳輸編碼；郵件已不存在時 `MailErrorReason.MessageMissing`；失敗或取消時串流中可能有部分資料，由呼叫端捨棄）。
  - 連線不屬於工作：不要登出或釋放它，工作結束後不再使用它。
  - 工作開始之前取消時不執行；進行中取消會中斷該連線的命令。工作的例外原樣交給呼叫端；無法建立連線（離線等）時擲出 `MailErrorException`；帳號的執行者沒有在執行（停用、移除、尚未啟動）時擲出 `InvalidOperationException`。
  - `MailSyncSupervisor` 是 sealed：單元測試需要替身時，在自己的資料夾定義一個窄的介面或委派，由一個轉接類別以監督者實作。

## 伺服器與資料庫的比對（給 P04-10 的 `verify`）

- `new SyncVerifier(IStorageReader).VerifyAsync(account, ImapSession session, ct)` → `IReadOnlyList<SyncDifference>`，完全一致時是空的。`SyncDifference(FolderPath, Folder, Kind, Uid, Detail)`；`SyncDifferenceKind`：`MissingFolder`、`ExtraFolder`、`GenerationMismatch`、`MissingLocally`、`ExtraLocally`、`FlagsDiffer`、`LabelsDiffer`。`Detail` 只有旗標、世代或標籤的識別碼，不含郵件內容。
- 只用讀取命令（列出資料夾、EXAMINE、旗標摘要）；`session` 是一條專用的連線（以 `ImapConnector.ConnectAsync(settings)` 或 `IImapSessionFactory` 建立，用完登出），比對期間不能有其他人使用。伺服器的操作失敗或抓取的回應不完整時擲出 `MailErrorException`。

## 寫入與儲存的變更

- `MailStore.PurgeOrphans(transaction, AccountId, DateTimeOffset orphanedBefore, int limit)`：依帳號與時間界線清除（由同步執行者呼叫）；`StorageMaintenance` 不再清除孤兒，`CollectionResult` 只有 `EvictedMessages`、`DeletedFiles`。
- 同步的寫入以 `ChangeOrigin.Sync`，孤兒清除以 `ChangeOrigin.Maintenance`。

## 已知限制（實作時要知道）

- 連線數上限只認得 `[LIMIT]` 回應碼；Dovecot 與 Gmail 以文字表達時，改用命令連線的退路不會觸發（P04-11 驗證）。
- 伺服器的 BYE 沒有結構化的訊號；只有閒置超過 60 秒的連線第一個命令以網路錯誤失敗時，執行者才立即重連而不計入失敗。
- 執行者的寫入使用 `UpsertCollection` 寫入偵測到的角色，不呼叫 `AssignRole`（它代表使用者指定）。
- 桌面程式之後要在從睡眠恢復時呼叫 `SystemResumed()`。

## 測試輔助（`tests/MailDesk.Integration.Tests/Sync/`）

- `SyncHarness.CreateAsync(...)`：一個 Dovecot 帳號、故障注入代理（逐字稿、隱藏能力）、可選的命令改寫中繼、暫存目錄中真正的郵件資料庫與內容檔案區，以及同步執行者（`StartActor`、`StopActorAsync`、`WaitForAsync`、`WaitForSyncedAsync`、`SyncNowAsync`、`VerifyAsync`、`AssertConsistentAsync`、`AssertOnlyReadCommands`、`QueryAsync`、`MessageIdOfAsync`、`FolderAsync`）。替身：`ManualClock`（手動推進的時間）、`TestNetwork`、`SwitchablePasswordSource`、`CountingSessionFactory`（`Refuse(purpose)`、`Attempts(purpose)`）、`CommandRewriter`。
- `SyncHarness` 呼叫 `MimeStartup.Configure()`，它改變整個程序的 MimeKit 預設值：使用它（或自己呼叫 `MimeStartup.Configure()`）的測試類別要加入既有的 `ProcessWideMimeSettings` 集合，釋放時還原。
- 可以直接使用這些輔助類別，**不要修改它們**（P04-09 與 P04-10 同時進行）；需要額外的組裝時在自己的測試資料夾中包裝或另寫。
