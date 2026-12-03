# Wave 2 共同附錄：已整合的 Wave 1 API

Wave 1 的 P04-02、03、04 已整合到 `feat/maildesk-rewrite`（P04-05 同步規劃器整合後另外補上）。下列型別可以直接使用；細節以原始碼與文件註解為準。

## 供應者描述（`src/MailDesk.Core/Accounts/Providers/`）

- `MailProviders`：`Google`、`Microsoft`、`ICloud`、`Yahoo`、`Fastmail`、`All`、`FindById(id)`、`FindByDomain(asciiDomain)`。
- `ProviderAutofill.TrySuggest(address, out ConnectionSuggestion?)`、`TrySuggestFor(provider, address, out …)`、`SuggestSecurity(port)`。
- `ServerSuggestion.ToServerSettings(SecretId secret, string? pinnedCertificate = null)`：有了機密之後組成 `ServerSettings`。

## OAuth 與憑證（`src/MailDesk.Core/Accounts/`、`src/MailDesk.Infrastructure/OAuth/`、`src/MailDesk.Infrastructure/Accounts/`）

- Core：`IOAuthAuthorizer`（`SignInAsync(client, expectedAddress?, authorizationStarted?, ct)` → `OAuthSignInResult`；`RevokeAsync`；`ForgetAccessToken(SecretId)`）、`IOAuthClientRegistry`（`GetAsync`、`ImportGoogleAsync`、`ImportMicrosoftAsync`、`CopyForAccountAsync`、`ListSecretsAsync`）。
- Infrastructure：`OAuthProviderDescriptor`、`OAuthTokenManager`、`services.AddOAuth()`；`MailCredentialSource : IMailCredentialSource`。

## IMAP 配接器與連線建立（`src/MailDesk.Infrastructure/Protocols/`）

- `ImapConnector.ConnectAsync(AccountConnectionSettings, ct)` → `ImapSession`；`SmtpConnector.ConnectAsync(settings, ct)` → `SmtpSession`（只到登入）；`services.AddMailProtocols()`；`MailConnectionOptions`（期限可縮短；只供測試與診斷的 `RedirectConnection` 把連線導向本機伺服器，特例判定與 TLS 主機名稱仍用設定中的主機）。
- `ImapSession`（全部唯讀）：`ListFoldersAsync()` → `FolderListing`（`RemoteFolder` 有 `Treatment`、`Role`（`CollectionRole`）、`SystemLabel`、`Status`）；`ExamineAsync(path)` → `FolderServerState`；`GetStatusAsync(paths)`；`FetchFlagsAsync(UidRange, ulong? changedSince)`／`FetchFlagsAsync(IEnumerable<uint>)` → `FetchResult<FlagSummary>`；`FetchSummariesAsync(UidRange)`／`FetchSummariesAsync(IEnumerable<uint>)` → `FetchResult<FullMessageSummary>`；`SearchExistingAsync(range)`；`CountExistingAsync(range)`（需要 ESEARCH）；`DownloadAsync(uid, part, Stream, IProgress<long>?)`（1 MB 分段、`BODY.PEEK`、原始位元組，尚未解除傳輸編碼）；`IdleAsync(onNotification, stopToken, ct)`；`TakeUnsolicitedChanges()`；`IsConnected`（任何失敗之後先看它，false 時捨棄工作階段）。
- `FetchResult<T>`：`Items`（依 UID 由小到大，不完整時是已收到的部分，仍然正確）、`Vanished`、`MessageLimitReached`、`Error`、`IsComplete`；`ExistingUids` 在不完整或 CHANGEDSINCE 的結果上擲出例外。抓取不擲例外；其他操作失敗擲出 `MailErrorException`。
- `FullMessageSummary`：`Uid`、`Flags`（`ImapFlagSet`）、`Keywords`、`ModSeq`、`InternalDate`、`Size`、`Envelope`（`ImapEnvelope`，位址是 `EnvelopeAddress(Name, Address, Group)`）、`Body`（`BodyStructurePart` 樹：`PartSpecifier`、`MediaType`、`MediaSubtype`、`Parameters`、`ContentId`、`ContentTransferEncoding`、`Disposition`、`Octets`、`FileName`、`Children`、`MessageEnvelope`、`MessageBody`、`Charset`）、`References`、`ListUnsubscribe`、`ListUnsubscribePost`、`PreviewText`、`GmailMessageId`、`GmailThreadId`、`Labels`（`GmailLabel`）。
- 單一部分郵件的本文部分編號是 `1`（MailKit 給的空字串已在配接器轉換）。

## 同步規劃器（P04-05，`src/MailDesk.Core/Sync/`；文件註解寫明了執行者要守的規則，必讀）

- `FolderRound SyncPlanner.StartRound(FolderRoundInput input)`：輸入是檢查點、伺服器狀態（STATUS 或 LIST-STATUS）、能力、快速或完整的一輪（`SyncPass`）、記憶體中的掃描狀態（`FolderScanMemory`）、已同步範圍內的本機副本數、本機最大的 UID、**`NewestLocalUids`**（已同步範圍、檢查點世代的副本中 UID 最大的 `min(400, 副本數)` 個；以與副本數相同的條件依 UID 由大到小 `LIMIT 400` 查詢；不一致時擲出 `ArgumentException`）與現在時間。`Current` 為 `null` 時這一輪沒事做，也不開啟資料夾。
- `FolderRound.Opened(FolderServerState opened)`：第一個需要網路的步驟（`OpenFolderStep`）之前 EXAMINE，把結果交給它；可能重新規劃。
- `StepOutcome FolderRound.Apply(StepResult result, LocalCopies local)`：輸出這個步驟的交易要寫入的 `Checkpoint`、要移除的 `RemovedUids`，以及下一輪 `Next`。結果：`StepResult.Fetched(uids, complete, vanished?)`、`.Searched(uids, complete)`、`.Counted(count, complete)`、`.Done`；本機副本依步驟的 `LocalCopiesNeeded` 提供 `LocalCopies.Listed(uids)`、`.Counted(n)` 或 `.None`。
- 步驟與配接器操作的對應：`OpenFolderStep` → `ExamineAsync` 後呼叫 `Opened`；`ResetGenerationStep` → 不需網路，一個交易內移除副本（`RemoveAllCopies` 時全部）並寫入 `NewCheckpoint`；`FetchFlagsStep` → `FetchFlagsAsync`（`Uids` 不是 `null` 時以 UID 集合，否則以 `Range` 加 `ChangedSince`、`Vanished`）；`FetchSummariesStep` → `FetchSummariesAsync`（範圍或集合）；`SearchUidsStep` → `SearchExistingAsync`；`CountUidsStep` → `CountExistingAsync`；`ComparePresenceStep`、`DiscardModSeqBaselineStep`、`AdvanceModSeqStep`、`RecordVerificationStep` → 只寫入檢查點。每個步驟的寫入優先級在 `step.Priority`（`SyncWritePriority`）。
- 規則：步驟失敗時不呼叫 `Apply`、不寫檢查點，捨棄這一輪，下一輪從資料庫的檢查點重新規劃；斷線時以不完整的結果呼叫 `Apply`、寫入已收到的資料，再捨棄這一輪。
- 其他：`FolderRound.Memory`（換新的一輪時替換保存的值）、`CoreStepsCompleted`、`StartedAt`、`HasMoreWork`、`RemainingSteps`；`SyncPlanner.RemovalsForVanished(checkpoint, openedUidValidity, vanished)`（連線上未經請求的 VANISHED）；`FolderScanMemory.AfterStart(startedAt)`；`SyncRoundSchedule.Order(...)`、`AfterFullRound(bool)`、`AfterQuickSync(bool)`；`OrphanSweep.Decide(now, lastSuccessfulRoundStarts)`。

## MIME 建模（P04-07，`src/MailDesk.Infrastructure/Mime/`）

- `IncomingMessageMapper.Map(FullMessageSummary) → MessageMapping`：`Message`（`IncomingMessage`，含部分的角色、傳輸編碼與退訂標頭）、`PreviewSnippet`（新建立的郵件以 `SetSnippet` 寫入）、`Problems`（`MessageDataProblem`，以 UID 記錄日誌）。不因單一郵件的資料擲出例外。
- `TransferDecoding.Open(Stream encoded, string? transferEncoding) → Stream`：邊讀邊解碼；`BodyTextDecoder.Decode(content, declaredCharset, messageId, section)`；`MessageSnippet.FromBody(...)`、`FromPreviewText(...)`；`HtmlText.ToPlainText(string)`。
- `MimeStartup.Configure()`：建立任何郵件用戶端之前呼叫（桌面程式已呼叫；命令列診斷與測試要自己呼叫）。

## 收件者歷史（P04-08，`src/MailDesk.Infrastructure/Storage/Recipients/`）

- `RecipientHistoryRecorder` 是交易參與者，已在 `AddMailboxStorage` 註冊；同步執行者寫入新郵件時自動更新，不需要呼叫。`IRecipientHistoryReader.FindAsync(account, prefix, limit)` 是排名查詢。

## MailKit 的限制（實作時要容忍）

- Gmail 模式下 ENVELOPE 的群組不被解析，群組名稱會成為一個沒有 `@` 的位址。
- IDLE 中的 EXPUNGE 通常不帶 UID；IDLE 的通知只當成「該資料夾有變化」。
- 只能從文字分辨的錯誤（`[ALERT]` 的應用程式密碼提示、SMTP 534、Microsoft 停用 IMAP）目前都歸入 `CredentialRejected`。

## 測試輔助

- Integration：`tests/MailDesk.Integration.Tests/Protocols/ProtocolTestSupport.cs`（以 Dovecot 帳號建立連線設定與憑證替身）；`tests/MailDesk.ProtocolTesting/Tls/`（自簽憑證的 TLS 中繼）。
- Infrastructure：`tests/MailDesk.Infrastructure.Tests/OAuth/InMemorySecretStore.cs`、`FakeAuthorizationServer.cs`；儲存的測試輔助見 Phase 3（`StorageScratch`、`TestStorage`、`MailFixture`、`MailOracle`）。
