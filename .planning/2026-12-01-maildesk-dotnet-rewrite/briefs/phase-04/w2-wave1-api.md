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

## MailKit 的限制（實作時要容忍）

- Gmail 模式下 ENVELOPE 的群組不被解析，群組名稱會成為一個沒有 `@` 的位址。
- IDLE 中的 EXPUNGE 通常不帶 UID；IDLE 的通知只當成「該資料夾有變化」。
- 只能從文字分辨的錯誤（`[ALERT]` 的應用程式密碼提示、SMTP 534、Microsoft 停用 IMAP）目前都歸入 `CredentialRejected`。

## 測試輔助

- Integration：`tests/MailDesk.Integration.Tests/Protocols/ProtocolTestSupport.cs`（以 Dovecot 帳號建立連線設定與憑證替身）；`tests/MailDesk.ProtocolTesting/Tls/`（自簽憑證的 TLS 中繼）。
- Infrastructure：`tests/MailDesk.Infrastructure.Tests/OAuth/InMemorySecretStore.cs`、`FakeAuthorizationServer.cs`；儲存的測試輔助見 Phase 3（`StorageScratch`、`TestStorage`、`MailFixture`、`MailOracle`）。
