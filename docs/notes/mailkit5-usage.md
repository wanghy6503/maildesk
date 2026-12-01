# MailKit 5 使用指南（同步引擎、郵件操作與寄送的實作者用）

本文整理 MailKit 5.0.0 與 MimeKit.Core 5.0.0 在 MailDesk 會用到的行為。每一條規則都對應到 [`tests/MailDesk.Integration.Tests/MailKit/`](../../tests/MailDesk.Integration.Tests/MailKit/) 中一個通過的整合測試，測試名稱就是規格；升級 MailKit 之後只要重跑這些測試，就知道哪些假設已經改變。程式碼範例都是從測試中節錄的實際寫法。

- 測試環境：Dovecot 2.4.5 容器、故障注入代理、行程內 SMTP 伺服器與 IMAP 重播伺服器，用法見 [協定測試基礎設施使用說明](protocol-testing.md)。
- 執行：`dotnet test --project tests/MailDesk.Integration.Tests --filter-namespace "*Tests.MailKit"`。
- 本文中的「實測」都是對上述環境；真實供應者（Gmail、Microsoft 365、iCloud 等）的差異列在最後一節「無法以這套基礎設施驗證的事項」。

## 0. 先讀這一節：會改變設計的發現

以下各點與 [協定決策紀錄](../adr/0006-mail-protocols-and-sync-engine.md) 的寫法有衝突或需要補充，依重要性排列。

1. **沒有 UIDPLUS 時，MailKit 的 `MoveToAsync` 與 `ExpungeAsync(uids)` 都會送出一般 `EXPUNGE`。** 做法是先找出其他已標記 `\Deleted` 的郵件、暫時取消它們的 `\Deleted`、送出 `EXPUNGE`、再把旗標加回去。這段期間若另一個用戶端把別的郵件標記刪除，那封郵件會被永久清除（測試實際重現了資料遺失）。決策中「不得以一般 EXPUNGE 作為退回方案」無法靠 MailKit 的 API 自動達成：**沒有 UIDPLUS 時絕對不能呼叫 `ExpungeAsync(uids)`，也不能在沒有 MOVE 時呼叫 `MoveToAsync`**，必須自行寫成「COPY → 加 `\Deleted` → 停止」。
2. **單一標頭超過 16 KB 時，摘要中的標頭整段靜默消失，`GetMessageAsync` 擲出 `FormatException`。** MimeKit 5 新增 `ParserOptions.MaxHeaderLength`（預設 16 KB）。很長的 `References`（數百封的討論串）會讓同一段抓取的 `Message-ID`、`In-Reply-To` 也一起變成空的，討論串歸併因此失效。必須在程式啟動、建立任何用戶端之前放寬 `ParserOptions.Default.MaxHeaderLength`。
3. **Big5、GB18030 必須在 MimeKit 第一次用到字元集之前登錄 `CodePagesEncodingProvider`。** MimeKit 5 不會自行登錄；太晚登錄對 MimeKit 無效。未登錄時 Big5 內文被當成 Latin-1 解出亂碼，`SetText("big5", …)` 擲出例外。
4. **凍結的 MIME 位元組只有在「規範形式」下才會原樣送出與附加。** 必須是 CRLF、以換行結尾、所有部分都是 7 位元傳輸編碼（quoted-printable 或 base64）、每行不超過 998 位元組、沒有 Bcc 標頭。伺服器沒有 8BITMIME 時，MailKit 會**直接改寫傳入的 `MimeMessage` 物件**（8 位元部分改成 base64），送出的位元組就和凍結的不同，之後再序列化這個物件也不再是原本的內容；有超過 998 位元組的行時，即使伺服器支援 8BITMIME 也會改成 quoted-printable 送出。SMTP 也只接受 `MimeMessage`，不能直接送位元組，必須先 `MimeMessage.Load`。
5. **IDLE 期間連線悄悄失效時，MailKit 完全察覺不到**，連 `DONE` 之後等待回應都不套用 `Timeout`。`IdleAsync` 可以靠取消 cancellation token 結束（同時中斷連線）；**`ImapIdleSession` 的等待被取消後卻只是送出 DONE 繼續等，不會結束，中斷連線之後何時結束也不確定（實測有時永遠不結束）**。同步引擎必須自己做看門狗，建議 IDLE 連線直接使用 `IdleAsync` 加上兩個期限（第 9.1 節）。另外，以 cancellation token 結束健康的 IDLE 會中斷連線；只有 done token 或 `ImapIdleSession` 的取消會正常送出 `DONE`。
6. **Dovecot 第一次以 CONDSTORE 開啟「只被 APPEND 過」的信箱時不回傳 HIGHESTMODSEQ。** MailKit 這時回報 `HighestModSeq = 0`，而且把這次開啟的資料夾視為不支援 mod-sequence：`CHANGEDSINCE` 與 `UNCHANGEDSINCE` 都在用戶端擲出 `NotSupportedException`，直到重新開啟。QRESYNC／CONDSTORE 路徑必須把 0 當成「沒有基準」。
7. **結果不明的判斷依據**：IMAP 的「命令送出前斷線」與「命令已生效但回覆遺失」擲出完全相同的例外；SMTP 只能從例外型別與傳輸進度判斷內容是否開始傳送。不重送的查證方式見第 9 節。以 `Message-ID` 搜尋時，`HEADER` 搜尋是子字串比對，必須再以 ENVELOPE 核對。
8. **預設值會洩漏電腦名稱**：SMTP 的 EHLO 送出本機主機名稱，`new MimeMessage()` 自動產生的 Message-ID 也以本機主機名稱為網域。寄送時必須設定 `SmtpClient.LocalDomain`，並以寄件者網域重新產生 Message-ID。
9. **OAUTHBEARER 的實作送出 `port=-1`**，向 Gmail 與 Microsoft 驗證時改用 XOAUTH2。

「任何收件者被拒就在 DATA 之前中止」：MailKit 的預設行為已經做到（送 RSET、不送 DATA），只是例外只說出第一位被拒的收件者；要取得每一位收件者的結果，用第 6.3 節的請求類別。

## 1. 與 MailKit／MimeKit 4.x 的差異

| 4.x 的寫法 | 5.0 的寫法 | 依據 |
|---|---|---|
| 參考 MailKit（連帶 BouncyCastle） | MailKit 只相依 `MimeKit.Core`，不再有 BouncyCastle；S/MIME 等要另加 `MimeKit.Cryptography` 並呼叫 `CryptographyModule.Initialize()` | 移轉指南；`Mimekit_core_is_the_assembly_and_neither_library_references_bouncy_castle` |
| `string r = client.Send(message)` | `SendResult r = await client.SendAsync(message, ct)`；`r.ResponseText`；狀態碼要轉型成 `SmtpSendResult` | 移轉指南；`Successful_send_returns_an_smtp_send_result_with_status_text_and_every_accepted_recipient` |
| 繼承 `SmtpClient` 覆寫 `OnRecipientNotAccepted` 等 | 繼承 `SmtpSendRequest` 覆寫同名方法（少了 `MimeMessage` 參數），以 `client.SendAsync(request, ct)` 寄送 | 移轉指南；第 6.3 節 |
| `client.DeliveryStatusNotificationType`、`GetEnvelopeId` | `SmtpSendRequest` 的 `DeliveryStatusNotificationType`、`EnvelopeId`、`DeliveryStatusNotifications` | 移轉指南 |
| `SmtpResponse.Response`、`MessageSentEventArgs.Response` | `ResponseText` | 移轉指南 |
| `client.Capabilities.HasFlag(ImapCapabilities.Idle)` | `client.Capabilities.Contains(ImapCapability.Idle)` | 移轉指南；第 2.1 節 |
| `client.Capabilities &= ~ImapCapabilities.Move` | `client.Capabilities.Disable(ImapCapability.Move)` | 移轉指南；`Disabling_a_capability_changes_mailkit_behaviour_but_not_the_raw_names` |
| `Capabilities.ToString()` 解析 | `Capabilities.Names`、`Contains(string)`、`GetValues("AUTH")` | 移轉指南；`Raw_capability_names_include_atoms_mailkit_does_not_model` |
| `client.EnableQuickResync()`、`EnableUTF8()` | `await client.EnableAsync(ImapFeatures.QuickResync \| ImapFeatures.UTF8Accept, ct)` | 移轉指南；`Enable_quick_resync_sends_one_enable_and_repeating_it_sends_nothing` |
| `uint? Size`、`ulong? folder.Size`、`uint MaxSize`、`int` 位移 | `long?`／`long`（`IMessageSummary.Size`、`IMailFolder.Size`、`SmtpClient.MaxSize`、`GetStreamAsync` 的位移與長度） | 移轉指南；`Summary_items_carry_envelope_flags_keywords_internal_date_64_bit_size_modseq_and_structure` |
| `summary.Folder` | 已移除；自己記住在哪個資料夾上呼叫 `FetchAsync` | 移轉指南 |
| `Send`、`MoveTo`、`CopyTo`、`Expunge`、`AddFlags` 是成員方法 | 變成擴充方法，檔案必須 `using MailKit;`；`MoveToAsync(uid, folder)` 單一 UID 版本回傳 `UniqueId?` | 移轉指南；實測 |
| `SaslMechanism.Create` 回傳 null | 擲出 `NotSupportedException`，改用 `TryCreate` | 移轉指南 |
| SMTP 多行回應以 `\n` 連接 | 以 `\r\n` 連接 | 移轉指南 |
| `SmtpProtocolException.Message` 帶有上一個回應 | 改用 `LastResponse` 與 `Command` | 移轉指南；第 6.5 節 |
| 解析例外訊息判斷是否重試 | `CommandException.ErrorType`、`IsTransient`、`ProtocolException.ErrorType`（但見第 6.4 節的 452） | 移轉指南；第 5、6 節 |
| 自己寫 IDLE 迴圈與計時器 | 可改用 `ImapIdleSession`（`client.CreateIdleSession()`） | 移轉指南；第 3.10 節 |
| 無法觀察部分完成 | `MoveRequest`、`CopyRequest`、`StoreFlagsRequest`、`AppendRequest`、`FetchRequest` 的 `OnStarted`／`OnCompleted` 回呼 | 移轉指南；第 4 節 |
| `using var client` 會登出 | `await using` 也不登出，仍要先 `DisconnectAsync(true)` | 移轉指南 |
| MimeKit `ExperimentalMimeParser` | 改名為 `MimeParser`（不再繼承 `MimeReader`），舊解析器改名 `LegacyMimeParser`；新解析器逐位元組保留原文 | 發行說明；第 7 節 |
| 標頭長度沒有上限 | `ParserOptions.MaxHeaderLength` 預設 16 KB，超過即 `FormatException` | 發行說明；第 0 節第 2 點 |

## 2. IMAP：連線、能力與驗證

### 2.1 能力集合

- 連線後的能力來自歡迎訊息；驗證成功的回應帶有 `[CAPABILITY ...]` 時整個集合被取代。Dovecot 登入前只宣告 `IMAP4rev1 LOGIN-REFERRALS ID ENABLE IDLE SASL-IR LITERAL+ AUTH=PLAIN AUTH=LOGIN`，登入後才有 MOVE、CONDSTORE、QRESYNC 等。伺服器的回應已帶能力時，MailKit 不另外送 `CAPABILITY`；沒帶時（重播腳本）會在登入後送一次。
- `Contains(ImapCapability)` 判斷 MailKit 認得的能力；`Contains(string)` 不分大小寫、必須是完整的原子（`"SNIPPET=FUZZY"`）；`GetValues("SORT")` 取 `KEY=VALUE` 的值；`Names` 是原始字串與順序。
- `Disable(ImapCapability.Move)` 讓 MailKit 改走退回路徑，但 `Names` 與 `Contains("MOVE")` 不變。
- `ENABLE` 不改變能力集合。

```csharp
bool canMove = client.Capabilities.Contains(ImapCapability.Move);
bool snippet = client.Capabilities.Contains("snippet=fuzzy");          // 原始原子，不分大小寫
IEnumerable<string> sort = client.Capabilities.GetValues("SORT");      // ["DISPLAY"]
client.Capabilities.Disable(ImapCapability.Move);                      // 只影響 MailKit 的行為
```

測試：`Capabilities_before_login_come_from_the_greeting_and_grow_after_authentication`、`Raw_capability_names_include_atoms_mailkit_does_not_model`、`Disabling_a_capability_changes_mailkit_behaviour_but_not_the_raw_names`。

### 2.2 ENABLE

- `EnableAsync(ImapFeatures.QuickResync)` 送出 `ENABLE QRESYNC CONDSTORE`；重複呼叫不再送命令。
- 必須在驗證之後、開啟任何資料夾之前呼叫，否則 `InvalidOperationException`（"Features need to be enabled immediately after authenticating."）。
- 伺服器沒宣告時擲出 `NotSupportedException`，不送任何命令（Dovecot 沒有 UTF8=ACCEPT）。

測試：`Enable_quick_resync_sends_one_enable_and_repeating_it_sends_nothing`、`Enable_after_selecting_a_folder_throws_invalid_operation`、`Enable_of_a_feature_the_server_lacks_throws_not_supported_without_sending_a_command`。

### 2.3 登入後自動送出的命令

驗證之後、呼叫端的第一個命令之前，MailKit 一定會送出以下命令，沒有找到可以關閉的選項；它們很便宜，接受即可。不送 `ID`、`ENABLE`。

| 伺服器能力 | 自動送出的命令 |
|---|---|
| 完整（Dovecot） | `NAMESPACE`、`LIST "" "INBOX" RETURN (SUBSCRIBED CHILDREN)`、`LIST (SPECIAL-USE) "" "*" RETURN (SUBSCRIBED CHILDREN)` |
| 沒有 SPECIAL-USE | 前兩個 |
| 沒有 NAMESPACE | `LIST "" ""` 加上前述兩個 LIST |
| 沒有 NAMESPACE 與 LIST-EXTENDED | `LIST "" ""`、`LIST "" "INBOX"` |

測試：`Login_is_followed_by_fixed_folder_discovery_commands`、`Xoauth2_sends_the_user_and_bearer_token_as_the_initial_response`。

### 2.4 驗證機制

- 以帳號密碼驗證時，MailKit 從雙方都支援的 SASL 機制中挑最強的（不含 OAuth 類）；伺服器宣告 `AUTH=PLAIN` 與 `SASL-IR` 時送 `AUTHENTICATE PLAIN <初始回應>` 一行完成；沒有 SASL-IR 時先等伺服器的空白續行「+ 」。
- 強制 SASL LOGIN：`client.AuthenticationMechanisms.Remove("PLAIN")`；強制 `LOGIN` 命令：`client.AuthenticationMechanisms.Clear()`；或直接傳入機制物件。
- MailKit 不檢查伺服器是否宣告該機制，照送，由伺服器拒絕。

```csharp
await client.ConnectAsync(host, port, SecureSocketOptions.None, ct);
client.AuthenticationMechanisms.Clear();                                   // 改用 LOGIN 命令
await client.AuthenticateAsync(user, password, ct);

await client.AuthenticateAsync(new SaslMechanismLogin(user, password), ct); // 指定 SASL 機制
```

測試：`Credentials_use_sasl_plain_with_the_initial_response_on_the_command_line`、`Without_sasl_ir_plain_waits_for_an_empty_continuation_before_sending_the_credentials`、`Removing_plain_from_the_mechanisms_selects_sasl_login`、`Clearing_the_mechanisms_forces_the_login_command`、`Explicit_sasl_mechanism_is_used_even_when_it_is_not_the_preferred_one`、`Mechanism_the_server_does_not_offer_is_sent_anyway_and_rejected_by_the_server`。

### 2.5 OAuth 2.0

- `new SaslMechanismOAuth2(user, accessToken)` 送出 `AUTHENTICATE XOAUTH2 <base64>`，內容是 `user=帳號^Aauth=Bearer 權杖^A^A`（`^A` 是 0x01），以 SASL-IR 放在同一行。SMTP 是 `AUTH XOAUTH2 <base64>`，內容相同。
- `new SaslMechanismOAuthBearer(user, accessToken)` 送出 `n,a=帳號,^Ahost=連線主機^Aport=-1^Aauth=Bearer 權杖^A^A`。`port=-1` 是 MailKit 的實作結果，建議 Gmail 與 Microsoft 一律用 XOAUTH2。
- 權杖被拒時 Gmail 會先送一個 base64 JSON 的挑戰，MailKit 自動回空行，之後擲出 `AuthenticationException`（訊息是 MailKit 的通用文字 "Authentication failed."）。連線仍在，換新權杖可在同一條連線重新驗證；未驗證時任何命令在用戶端就擲出 `ServiceNotAuthenticatedException`。

```csharp
await client.AuthenticateAsync(new SaslMechanismOAuth2("alice@example.com", accessToken), ct);
```

測試：`Xoauth2_sends_the_user_and_bearer_token_as_the_initial_response`、`Oauthbearer_sends_a_gs2_header_with_host_and_a_port_of_minus_one`、`Rejected_oauth_token_gets_an_empty_reply_to_the_error_challenge_and_a_refreshed_token_can_retry`、`Xoauth2_sends_user_and_bearer_token_as_the_initial_response_of_auth`（SMTP）。

### 2.6 驗證失敗

| 情況 | 例外 | 之後的狀態 |
|---|---|---|
| 密碼錯誤 | `AuthenticationException`，無 `InnerException` | 仍連線、未驗證，可在同一條連線重試 |
| 伺服器不支援的機制 | `AuthenticationException`，訊息是伺服器的文字 | 仍連線 |
| 驗證途中斷線 | `ImapProtocolException`，`ErrorType = UnexpectedDisconnect` | `IsConnected = false`；同一個 `ImapClient` 可再 `ConnectAsync` |

不要解析 `Message` 判斷原因，它有時是伺服器文字、有時是 MailKit 的文字。

測試：`Wrong_password_throws_authentication_exception_and_the_same_connection_can_retry`、`Mechanism_the_server_does_not_offer_is_sent_anyway_and_rejected_by_the_server`、`Connection_dropped_during_authentication_throws_protocol_exception_and_the_client_can_connect_again`。

### 2.7 並行規則

- **一個 `ImapClient` 同一時間只能有一個命令。** 非同步呼叫不會排隊：命令進行中再呼叫任何方法，立刻擲出 `InvalidOperationException`（"The ImapClient is currently busy processing a command in another thread. Lock the SyncRoot property…"），該命令不會送出，進行中的命令不受影響。套件附的 FAQ 說非同步方法「已經替你上鎖」，實際行為是立即失敗，不是等待。
- `SyncRoot` 只用於同步 API 的多執行緒存取；MailDesk 全部用非同步 API，應以「每條連線一個序列化執行者」保證一次只有一個呼叫。
- 資料夾事件（`CountChanged`、`MessageFlagsChanged`、`MessageExpunged`、`MessagesVanished`…）在命令進行中、讀取回應的執行緒上同步觸發，`await` 返回之前就已觸發完畢。**事件處理常式內不能下命令**：呼叫會回傳一個以 `InvalidOperationException` 失敗的工作（不是同步擲出）。處理常式只記錄資料，命令完成後再處理。
- 不同的 `ImapClient` 各有自己的連線與鎖，可同時運作；命令連線與 IDLE 連線因此用兩個物件。

測試：`Overlapping_async_commands_on_one_client_throw_instead_of_queueing`、`Folder_events_fire_inside_the_running_command_and_a_command_issued_from_a_handler_is_rejected`、`Two_clients_for_the_same_account_run_commands_concurrently`、`Commands_on_an_idling_client_throw_until_idle_is_ended`。

## 3. IMAP：資料夾狀態與同步

### 3.1 開啟資料夾

- `OpenAsync(FolderAccess.ReadWrite)` 送 `SELECT INBOX (CONDSTORE)`（伺服器有 CONDSTORE 時 MailKit 自動加上），`ReadOnly` 送 `EXAMINE`。開啟後 `UidValidity`、`UidNext`、`HighestModSeq`、`Count`、`PermanentFlags`、`Access` 都已就緒；`EXAMINE` 的 `PermanentFlags` 是 `None`。
- UIDVALIDITY 改變時，重新開啟就直接採用新值，**不觸發 `UidValidityChanged`**；必須自己和保存的值比較。重建後的資料夾 UID 從 1 重新編號，數值可能與舊 epoch 完全相同。

```csharp
await folder.OpenAsync(FolderAccess.ReadOnly, ct);
if (folder.UidValidity != saved.UidValidity)
{
    // 整個快取作廢，舊 UID 不能再指涉任何郵件
}
```

測試：`Open_reports_uidvalidity_uidnext_highestmodseq_count_and_access`、`Uidvalidity_change_is_seen_on_reopen_but_raises_no_uidvalidity_changed_event`。

### 3.2 Dovecot 的 HIGHESTMODSEQ 特例

信箱只被 APPEND 過、第一次以 CONDSTORE 開啟時，Dovecot 的回應既沒有 `HIGHESTMODSEQ` 也沒有 `NOMODSEQ`。MailKit 回報 `HighestModSeq = 0`，而且這次開啟期間 `FetchAsync(…, changedSince, …)` 與 `AddFlagsAsync(…, unchangedSince, …)` 都擲出 `NotSupportedException`（"The ImapFolder does not support mod-sequences."）。關閉後重新開啟就正常。

規則：`HighestModSeq == 0` 一律視為「沒有基準」，該次同步走 UID 範圍比對（第 3.6 節），下一次開啟再取得基準；不要把 0 存成基準。

測試：`First_condstore_select_of_a_mailbox_that_only_received_appends_omits_highestmodseq`。

### 3.3 QRESYNC

- 先 `EnableAsync(ImapFeatures.QuickResync)`，再以保存的狀態開啟：`OpenAsync(access, uidValidity, highestModSeq, knownUids, ct)`，送出 `SELECT INBOX (QRESYNC (uidvalidity modseq 1:5))`。沒有先 ENABLE 會擲出 `InvalidOperationException`。
- 事件在 `OpenAsync` 返回之前依序觸發：`CountChanged`（EXISTS）→ `MessagesVanished`（`Earlier = true`，已刪除的 UID）→ 每封變更過的已知郵件一個 `MessageFlagsChanged`（帶 `UniqueId`、`Flags`、`ModSeq`）→ `Opened`。開啟完成時 `HighestModSeq` 已更新。
- **已知 UID 範圍之外的新郵件不會回報**，要靠 `UidNext` 或 `Count` 發現。
- 不帶已知 UID 時送 `(QRESYNC (uidvalidity modseq))`，回報自 modseq 以來刪除的所有 UID。
- 保存的 UIDVALIDITY 不相符時，伺服器忽略 QRESYNC 參數，開啟成功但沒有任何事件；只有比較 `UidValidity` 才知道要完整重新同步。
- 啟用後，選取中的刪除以 `MessagesVanished`（`Earlier = false`，帶 UID）回報，接著 `CountChanged`；不再有 `MessageExpunged`。
- 以 UID 範圍做 `FetchAsync(UniqueIdRange.All, modseq, items)` 時，MailKit 自動加上 `VANISHED`：`UID FETCH 1:* (…) (CHANGEDSINCE n VANISHED)`。回傳值只有變更過的郵件，刪除只透過 `MessagesVanished`（`Earlier = true`）取得。

```csharp
await client.EnableAsync(ImapFeatures.QuickResync, ct);
var vanished = new List<UniqueId>();
var changed = new List<(UniqueId? Uid, MessageFlags Flags, ulong? ModSeq)>();
folder.MessagesVanished += (_, e) => vanished.AddRange(e.UniqueIds);
folder.MessageFlagsChanged += (_, e) => changed.Add((e.UniqueId, e.Flags, e.ModSeq));
await folder.OpenAsync(FolderAccess.ReadWrite, saved.UidValidity, saved.HighestModSeq, knownUids, ct);
// 事件已全部觸發；接著用 folder.UidNext 抓新郵件
```

測試：`Quick_resync_open_reports_earlier_vanished_uids_then_changed_flags_before_the_open_completes`、`Quick_resync_with_a_stale_uidvalidity_reports_nothing_and_the_caller_must_compare_uidvalidity`、`Quick_resync_without_known_uids_reports_every_uid_expunged_since_the_modseq`、`Once_qresync_is_enabled_expunges_while_selected_arrive_as_vanished_with_uids`、`Uid_fetch_changed_since_adds_the_vanished_modifier_and_reports_deletions_only_through_the_event`、`Quick_resync_open_without_enable_throws_invalid_operation`。

### 3.4 只有 CONDSTORE

- `EnableAsync(ImapFeatures.QuickResync)` 擲出 `NotSupportedException`。
- `FetchAsync(UniqueIdRange.All, modseq, items)` 送 `UID FETCH 1:* (…) (CHANGEDSINCE n)`，只回傳變更過的郵件，**完全不提刪除**。
- 刪除要另外核對：以 `SearchAsync(SearchQuery.Uids(known))` 問已知範圍內還在的 UID，差集就是刪除的。
- 選取中的刪除只有 `MessageExpunged`，只帶序號（從 0 起算）不帶 UID，必須自己維護序號與 UID 的對照。

```csharp
IList<IMessageSummary> changed = await folder.FetchAsync(UniqueIdRange.All, saved.HighestModSeq,
    MessageSummaryItems.UniqueId | MessageSummaryItems.Flags | MessageSummaryItems.ModSeq, ct);
IList<UniqueId> present = await folder.SearchAsync(SearchQuery.Uids(known), ct);
IEnumerable<UniqueId> deleted = known.Except(present);
```

測試：`Changed_since_fetch_returns_only_changed_messages_and_says_nothing_about_deletions`、`Deletions_are_found_by_comparing_uid_search_all_with_the_known_uids`、`Expunge_while_selected_without_qresync_reports_an_index_and_no_uid`。

### 3.5 兩者皆無

- `SELECT`／`EXAMINE` 不帶 CONDSTORE，`HighestModSeq = 0`；帶 `changedSince` 的 `FetchAsync` 擲出 `NotSupportedException`。
- 同步方式：`SearchQuery.Uids(known)` 找刪除、`FetchAsync(known ∩ present, Flags)` 取旗標、`FetchAsync(new UniqueIdRange(new UniqueId(savedUidNext), UniqueId.MaxValue), …)` 取新郵件（送出 `UID FETCH n:*`）。
- **陷阱：`n:*` 中的 `*` 是目前最大的 UID。沒有新郵件時範圍變成「最大 UID:n」，一定回傳最後一封舊郵件。** 必須過濾掉小於保存的 UIDNEXT 的結果。MailKit 提供 `UniqueIdRange`、`UniqueIdSet`、`SearchQuery.Uids`，沒有更高階的比對工具。

測試：`Without_condstore_highestmodseq_is_zero_and_changed_since_fetch_is_not_supported`、`Plain_sync_finds_deletions_flag_changes_and_new_messages_from_uid_lists`、`Uid_range_from_uidnext_to_star_returns_the_last_message_when_nothing_is_new`。

### 3.6 抓取摘要

- 項目對應：`UniqueId | Envelope | Flags | InternalDate | Size | ModSeq | BodyStructure` 送出 `UID FETCH n (UID FLAGS INTERNALDATE RFC822.SIZE ENVELOPE BODYSTRUCTURE MODSEQ)`。`Size` 是 `long?`；關鍵字在 `Keywords`；`TextBody`、`HtmlBody`、`Attachments`、`BodyParts` 由結構推得。
- 標頭子集：`new FetchRequest(items) { Headers = new HeaderSet(["In-Reply-To", "Message-ID", "List-Unsubscribe"]) }` 送 `BODY.PEEK[HEADER.FIELDS (…)]`；`MessageSummaryItems.References` 解析成 `summary.References`（不含角括號）；`summary.Headers[…]` 是原始值（含角括號）；沒有的標頭就是 `null`。
- 預覽文字：伺服器有 PREVIEW 時以 `PREVIEW` 項目向伺服器取得；沒有時 MailKit 自己下載文字部分的開頭來產生。
- 批次：`FetchAsync(0, -1, …)` 是一個 `FETCH 1:* …`；5000 個不連續 UID 也只送一個命令（超過 20,000 字元，Dovecot 接受；其他伺服器的命令長度上限未驗證），需要時由呼叫端自行分批。
- **抓取途中斷線時回傳值整個遺失**；斷線前已收到的摘要只能從 `MessageSummaryFetched` 事件取得；`FetchRequest.OnStarted` 有被呼叫，`OnCompleted` 沒有。
- 見第 0 節第 2 點：單一標頭超過 16 KB 時摘要中的標頭整段為空，ENVELOPE（伺服器解析）不受影響。

```csharp
var request = new FetchRequest(MessageSummaryItems.UniqueId | MessageSummaryItems.References)
{
    Headers = new HeaderSet(["In-Reply-To", "Message-ID", "List-Unsubscribe"]),
};
folder.MessageSummaryFetched += (_, e) => partial.Add(e.Message);   // 斷線時唯一能保住已收到資料的地方
IList<IMessageSummary> summaries = await folder.FetchAsync(uids, request, ct);
```

測試：`Summary_items_carry_envelope_flags_keywords_internal_date_64_bit_size_modseq_and_structure`、`Header_subset_is_fetched_with_header_fields_and_absent_headers_are_simply_missing`、`Preview_text_uses_the_server_preview_when_advertised_and_downloads_the_text_part_otherwise`、`Whole_folder_fetch_is_one_command_and_a_long_uid_list_is_not_split`、`Connection_cut_mid_fetch_delivers_earlier_summaries_only_through_the_fetched_event`。

### 3.7 按部分下載

- 部分代號：`mixed(related(alternative(text, html), image), pdf)` 依序是 `1.1.1`、`1.1.2`、`1.2`、`2`。BODYSTRUCTURE 的 `ContentId` 保留角括號（`<logo@example.com>`），MimeKit 的 `MimePart.ContentId` 沒有，比對 `cid:` 前要先去掉。
- `GetBodyPartAsync(uid, part)` 送 `BODY.PEEK[n.MIME] BODY.PEEK[n]`，回傳 `MimeEntity`：文字部分是 `TextPart`（`.Text` 由 MimeKit 依傳輸編碼與字元集解碼）；附件是 `MimePart`，內容仍是 base64 原文，`Content.DecodeToAsync` 時才解碼。**MailKit 不使用 BINARY**。
- `GetHeadersAsync(uid, part)` 送 `BODY.PEEK[n.MIME]`；Unicode 檔名預設是 RFC 2231（`filename*=utf-8''…`）。
- `GetStreamAsync(uid)` 送 `BODY.PEEK[]`，回傳的是**完整讀進記憶體**的 `MemoryBlockStream`，內容與附加時逐位元組相同；`ITransferProgress.Report(bytes, total)` 回報整封大小。`GetStreamsAsync` 的回呼拿到的也是已經緩衝好的資料流，真正的「串流到呼叫端」並不存在。
- 大附件以分段範圍下載：`GetStreamAsync(uid, "2", offset, 4096)` 送 `BODY.PEEK[2]<offset.4096>`，最後一段較短，超過結尾回傳空資料流，可據此續傳並限制記憶體用量。

```csharp
MimeEntity entity = await folder.GetBodyPartAsync(uid, summary.Attachments.Single(), ct);
await ((MimePart)entity).Content!.DecodeToAsync(destination, ct);

long offset = 0;
while (true)
{
    using Stream piece = await folder.GetStreamAsync(uid, "2", offset, 4096, ct);
    await piece.CopyToAsync(file, ct);
    offset += piece.Length;
    if (piece.Length < 4096) break;
}
```

測試：`Body_structure_gives_part_specifiers_for_alternative_inside_related_inside_mixed`、`Text_part_download_fetches_its_mime_headers_and_body_and_mimekit_decodes_the_text`、`Attachment_download_returns_the_still_encoded_part_and_decoding_is_done_by_mimekit`、`Part_headers_are_fetched_from_the_mime_section_with_rfc2231_file_names`、`Complete_raw_message_arrives_in_a_memory_buffer_identical_to_the_appended_bytes`、`Streams_callback_receives_each_message_already_buffered_for_copying_to_a_caller_stream`、`Partial_ranges_download_a_section_in_chunks_that_reassemble_exactly`。

### 3.8 字元集與超長標頭

- **程式啟動時、使用 MimeKit 之前**：

  ```csharp
  Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
  ParserOptions.Default.MaxHeaderLength = 1024 * 1024;   // 數值由產品決定；預設 16 KB 太小
  ```

- 未登錄時：`TextPart.SetText("big5", …)` 擲出 `NotSupportedException`（"The 'big5' encoding is not supported."），宣告 Big5 的內文被當成 Latin-1。MimeKit 在第一次用到字元集時就決定能用哪些編碼，之後才登錄無效。
- 登錄後：Big5、GB18030、UTF-8 的內文與 `=?big5?b?…?=` 等主旨都正確解碼（MailKit 的 ENVELOPE 主旨同樣由 MimeKit 解碼）。
- MimeKit 完全信任宣告的字元集：UTF-8 位元組宣告成 Big5 會解出亂碼，Big5 位元組宣告成 UTF-8 會出現替代字元 U+FFFD；`textPart.GetText(encoding)` 可以用正確的編碼重新解碼。偵測錯誤宣告是產品的責任。
- `ParserOptions.Default` 是用戶端第一次開啟資料夾、解析郵件時取用並固定下來的，所以同樣要在建立任何用戶端之前設定。未放寬時 `GetMessageAsync` 擲出 `FormatException`（"Header at offset … exceeds the maximum header length of 16384 bytes."），原始內容仍可用 `GetStreamAsync` 取回自行解析。

測試：`Traditional_chinese_text_and_subject_decode_by_the_declared_charset`、`Wrongly_declared_charsets_decode_to_garbage_and_get_text_with_the_right_encoding_recovers`、`Without_registering_code_pages_mimekit_cannot_encode_big5_and_decodes_it_as_latin_1`、`Registering_code_pages_after_mimekit_first_used_a_charset_has_no_effect_on_it`、`Header_longer_than_16_kb_breaks_message_parsing_and_wipes_summary_headers_unless_the_limit_is_raised_before_connecting`。

### 3.9 IDLE

- `IdleAsync(doneToken, cancellationToken)`；資料夾必須先開啟。IDLE 進行中對同一個用戶端下任何命令都擲出 `InvalidOperationException`。
- 另一條連線造成的變化，以事件在 IDLE 進行中（`IsIdle == true`）、讀取回應的執行緒上觸發：
  - 新郵件：`CountChanged`。
  - 旗標：`MessageFlagsChanged`，**未啟用 QRESYNC 時沒有 `UniqueId`，只有序號**，旗標含 `\Recent`；啟用 QRESYNC 後帶 UID。
  - 刪除：`MessageExpunged`（序號）；**刪除造成的 `CountChanged` 延到命令結束（送出 DONE 之後）才觸發**。
- 結束方式：
  - done token：送 `DONE`，等回應，連線保留。
  - cancellation token：**不送 DONE，直接中斷連線**（`OperationCanceledException`、`IsConnected == false`）。
  - `ImapIdleSession` 的取消：送 `DONE`，連線保留。
- 連線在 IDLE 中被切斷：立刻 `ImapProtocolException`（`UnexpectedDisconnect`）。
- **連線停滯（不再有任何資料往來）：完全察覺不到。** IDLE 等待通知時不套用 `Timeout`（伺服器靜默三倍 `Timeout` 仍正常）；送出 DONE 之後等待回應也不套用 `Timeout`；`IdleAsync` 只有取消 cancellation token 才會以 `OperationCanceledException` 結束並中斷連線。
- **`ImapIdleSession` 在停滯的連線上被取消時不會結束**（它送出 DONE 後一直等），必須另外 `DisconnectAsync`；中斷之後這個工作何時結束不確定（探測時曾在中斷、釋放、兩端 socket 都關閉後仍未結束），呼叫端只能放棄它、換一個新的 `ImapClient`。
- `ImapIdleSession`（`client.CreateIdleSession(options)`）：`WaitForChangesAsync` 回傳一批 `ImapIdleChanges`，`Events` 依伺服器順序（`MessageChangedIdleEvent`、`CountChangedIdleEvent`、`FolderStatusChangedIdleEvent`…），`MessagesArrived` 表示有新信；返回時 IDLE 已結束，可直接從 `PreviousCount` 抓新郵件。`RefreshInterval`（預設 9 分鐘）到期自動重送 IDLE；伺服器沒有 IDLE 時以 `PollInterval`（預設 1 分鐘）送 NOOP。MailKit 不檢查 RFC 2177 的 29 分鐘上限（30 分鐘也接受），0 或負值擲出 `ArgumentOutOfRangeException`。
- 可以 IDLE 多久：IDLE 本身不受 `Timeout` 限制；上限取決於伺服器與中間的 NAT／防火牆。建議以 `RefreshInterval` 不超過 9 分鐘重送，並加看門狗（第 9.1 節）。Dovecot 的閒置通知間隔與真實供應者的斷線時間未驗證。

```csharp
ImapIdleSession session = client.CreateIdleSession(new ImapIdleOptions { RefreshInterval = TimeSpan.FromMinutes(9) });
ImapIdleChanges changes = await session.WaitForChangesAsync(ct);   // 返回時已不在 IDLE
if (changes.MessagesArrived)
{
    CountChangedIdleEvent count = changes.Events.OfType<CountChangedIdleEvent>().Last();
    IList<IMessageSummary> fresh = await client.Inbox.FetchAsync(count.PreviousCount, -1, MessageSummaryItems.UniqueId, ct);
}
```

測試：`Idle_reports_new_mail_flag_changes_and_expunges_made_on_a_command_connection`、`With_qresync_enabled_unsolicited_flag_updates_carry_the_uid`、`Idle_session_returns_one_batch_in_server_order_and_leaves_the_client_free`、`Cancelling_idle_through_the_cancellation_token_drops_the_connection`、`Cancelling_an_idle_session_ends_idle_with_done_and_keeps_the_connection`、`Connection_cut_during_idle_ends_idle_at_once_with_a_protocol_exception`、`Quiet_idle_is_not_subject_to_the_client_timeout`、`Stalled_connection_during_idle_goes_unnoticed_and_done_waits_until_the_cancellation_token_aborts`、`Cancelled_idle_session_on_a_stalled_connection_does_not_complete_until_the_client_is_disconnected`、`Idle_with_a_done_deadline_and_a_later_abort_deadline_ends_normally_or_drops_a_stalled_connection`、`Idle_session_reissues_idle_after_the_refresh_interval`、`Idle_options_reject_non_positive_intervals_but_allow_more_than_29_minutes`、`Idle_session_polls_with_noop_when_idle_is_not_advertised`、`Commands_on_an_idling_client_throw_until_idle_is_ended`。

### 3.10 不用 IDLE 的輪詢

- `NoOpAsync` 會帶回選取中資料夾的待處理通知，事件在 NOOP 期間觸發（例如先 `MessageFlagsChanged` 再 `CountChanged`）。
- 未選取的資料夾用 `StatusAsync(StatusItems.Count | Unread | UidNext | UidValidity | HighestModSeq | Size, ct)`，送 `STATUS 名稱 (MESSAGES UIDNEXT UIDVALIDITY UNSEEN HIGHESTMODSEQ SIZE)`，不影響目前選取的資料夾；`Size` 是 `long?`。

測試：`Noop_delivers_pending_changes_of_the_selected_folder_through_folder_events`、`Status_reports_counts_and_modseq_of_a_folder_that_is_not_selected`、`Idle_session_polls_with_noop_when_idle_is_not_advertised`。

## 4. IMAP：變更操作

### 4.1 旗標與關鍵字

- `AddFlagsAsync(uid, flags, keywords, silent, ct)` 送 `UID STORE n +FLAGS.SILENT (\Flagged \Seen $Project)`；`RemoveFlagsAsync` 是 `-FLAGS.SILENT`，`SetFlagsAsync` 是 `FLAGS.SILENT`（整組取代）。
- 非靜默時觸發帶 UID 的 `MessageFlagsChanged`；靜默時 Dovecot 仍回傳 `FETCH (UID n MODSEQ (m))`，所以兩者都會觸發 `ModSeqChanged`，可以取得新的 mod-sequence。
- 條件式儲存：`AddFlagsAsync(uids, unchangedSince, flags, silent, ct)` 送 `UID STORE 1:3 (UNCHANGEDSINCE n) +FLAGS.SILENT (\Seen)`，**回傳沒有被修改的 UID**（伺服器回應 `[MODIFIED 2]`），其餘郵件已套用。`StoreFlagsRequest` 子類別的 `OnCompleted(folder, uids, unmodified)` 也提供同樣的資訊。需要 mod-sequence 已啟用的資料夾（第 3.2 節）。

```csharp
IList<UniqueId> notUpdated = await folder.AddFlagsAsync(uids, unchangedSince, MessageFlags.Seen, true, ct);
// notUpdated 中的郵件被別人改過：重新讀取它們的旗標再決定
```

測試：`Add_remove_and_set_flags_and_keywords_are_stored_on_the_server`、`Non_silent_store_reports_the_new_flags_through_the_event_and_silent_store_only_the_modseq`、`Conditional_store_skips_messages_modified_by_another_client_and_returns_their_uids`、`Store_request_completion_callback_receives_the_updated_and_the_skipped_uids`。

### 4.2 MOVE

| 伺服器 | MailKit 送出的命令 | 回傳的 `UniqueIdMap` |
|---|---|---|
| 有 MOVE | `UID MOVE 1:3 Archive` | 由 COPYUID 取得來源與目的 UID |
| 沒有 MOVE、有 UIDPLUS | `UID COPY`、`UID STORE +FLAGS.SILENT (\Deleted)`、`UID EXPUNGE`；別人標記刪除的郵件不受影響 | 有對照 |
| 兩者都沒有 | `SEARCH UID n`、`COPY 序號`、`UID STORE +\Deleted`、`UID SEARCH RETURN (ALL) DELETED NOT UID n`、對其他已刪除郵件 `-\Deleted`、**`EXPUNGE`**、再 `+\Deleted` | 空的（伺服器即使送了 COPYUID 也被忽略） |

**規則**：沒有 MOVE 時不要呼叫 `MoveToAsync`，自己寫退回路徑：

```csharp
if (client.Capabilities.Contains(ImapCapability.Move))
{
    UniqueIdMap map = await source.MoveToAsync(uids, destination, ct);
}
else
{
    UniqueIdMap map = await source.CopyToAsync(uids, destination, ct);   // 沒有 UIDPLUS 時 map 是空的
    await source.AddFlagsAsync(uids, MessageFlags.Deleted, true, ct);
    if (client.Capabilities.Contains(ImapCapability.UidPlus))
    {
        await source.ExpungeAsync(uids, ct);                             // UID EXPUNGE
    }
    // 沒有 UIDPLUS：停在這裡，郵件保留 \Deleted，等使用者明確「清空資料夾」
}
```

`MoveRequest` 子類別的 `OnStarted(folder, uids)` 與 `OnCompleted(folder, map)` 會回報每一批實際搬移的郵件。回覆遺失的處理見第 9.4 節。

測試：`Recommended_fallback_move_never_sends_a_bare_expunge`（上面的程式碼，有無 UIDPLUS 兩種情況）、`Move_with_the_move_extension_is_one_uid_move_and_returns_the_copyuid_mapping`、`Move_without_the_move_extension_uses_copy_store_and_uid_expunge_and_never_a_bare_expunge`、`Move_without_move_and_uidplus_sends_a_bare_expunge_and_briefly_undeletes_messages_another_client_deleted`、`Move_request_callbacks_report_exactly_what_the_server_moved`、`Lost_move_reply_is_resolved_by_looking_for_the_uid_in_the_source_and_the_message_id_in_the_destination`、`Disabling_a_capability_changes_mailkit_behaviour_but_not_the_raw_names`。

### 4.3 COPY

`CopyToAsync(uids, destination)` 有 UIDPLUS 時送 `UID COPY` 並回傳對照；沒有宣告 UIDPLUS 時改送 `SEARCH UID` 加序號 `COPY`，回傳空的對照。

測試：`Copy_returns_the_uid_map_only_when_uidplus_is_advertised`。

### 4.4 只清除指定的郵件

- 有 UIDPLUS：`ExpungeAsync(uids)` 送 `UID EXPUNGE`，別人標記刪除的郵件保留。
- **沒有 UIDPLUS：`ExpungeAsync(uids)` 送一般 `EXPUNGE`。** 在 MailKit 的 `SEARCH DELETED` 與 `EXPUNGE` 之間被另一個用戶端標記刪除的郵件會被永久清除（測試以代理延遲 EXPUNGE、期間由另一條連線標記刪除，重現了這個遺失）。
- `ExpungeAsync()`（不帶 UID）是一般 `EXPUNGE`，清除任何人標記刪除的郵件；只用於使用者明確的「清空資料夾」。

測試：`Expunging_specific_uids_uses_uid_expunge_and_spares_messages_another_client_marked_deleted`、`Without_uidplus_expunging_specific_uids_falls_back_to_a_bare_expunge_that_can_destroy_a_concurrent_deletion`、`Expunge_without_uids_removes_every_message_marked_deleted_by_anyone`。

### 4.5 APPEND

- `AppendAsync(new AppendRequest(message, flags, internalDate) { Keywords = … })` 回傳伺服器以 APPENDUID 指派的 UID；旗標、關鍵字與 INTERNALDATE 都保留。`AppendRequest.OnCompleted(folder, uid)` 也會拿到 UID。
- 多封一起附加時用一個 MULTIAPPEND 命令，UID 依輸入順序；沒有 MULTIAPPEND 時逐封 APPEND。
- 大型郵件（3 MB）以一個 `{N+}` 非同步 literal 送出（LITERAL+），內容完整保存。
- **以 CRLF 換行、以換行結尾的凍結位元組，`MimeMessage.Load` 後附加，伺服器保存的位元組與凍結的完全相同**（包含小寫標頭名稱、折行的主旨、8 位元內文）。LF 換行會變成 CRLF；結尾沒有換行時會被補上 CRLF。
- 資料夾已被刪除：伺服器回 `NO [TRYCREATE]`，MailKit 擲出 `FolderNotFoundException`（`FolderName` 是資料夾名稱），連線仍可用。
- 回覆遺失的處理見第 9.4 節。

```csharp
MimeMessage frozenCopy = MimeMessage.Load(new MemoryStream(frozenBytes), ct);
UniqueId? uid = await sent.AppendAsync(new AppendRequest(frozenCopy, MessageFlags.Seen), ct);
```

測試：`Append_returns_the_appenduid_and_keeps_flags_keywords_and_internal_date`、`Several_messages_go_in_one_multiappend_command_and_one_by_one_without_it`、`Large_message_is_sent_as_one_non_synchronizing_literal_and_stored_intact`、`Message_parsed_from_frozen_bytes_is_stored_byte_for_byte`、`Frozen_bytes_with_bare_line_feeds_or_without_a_final_newline_are_not_stored_identically`、`Lost_append_reply_is_resolved_by_searching_the_message_id_instead_of_appending_again`、`Append_to_a_folder_deleted_meanwhile_throws_folder_not_found_after_a_trycreate_reply`。

### 4.6 資料夾

- `client.PersonalNamespaces`（Dovecot：一個，路徑 `""`，分隔字元 `/`）；`client.GetFolder(namespace).GetSubfoldersAsync(false, ct)` 列出資料夾；`GetFolder(SpecialFolder.Sent)` 與 `Attributes` 帶 SPECIAL-USE。
- `CreateAsync(name, true, ct)` 送 `CREATE` 後以 `LIST` 取回資料夾；`RenameAsync(parent, name)`、`SubscribeAsync`、`GetSubfoldersAsync(true)`（只列已訂閱）、`DeleteAsync` 都對應同名命令。
- **建立已存在的資料夾視為成功**：伺服器回 `NO [ALREADYEXISTS]`，MailKit 不擲例外，回傳既有的資料夾。Dovecot 的自動建立資料夾（Drafts、Sent…）在第一次使用前並不真正存在，`CREATE` 直接回 OK。
- 非 ASCII 名稱：沒有 UTF8=ACCEPT 時以 modified UTF-7 傳送（`專案` 是 `&XAhoSA-`），`FullName` 是解碼後的 Unicode；啟用 UTF8=ACCEPT 後以 UTF-8 的引號字串傳送（`CREATE "專案"`）。

測試：`Folder_list_carries_special_use_attributes_under_the_personal_namespace`、`Create_rename_subscribe_and_delete_a_folder`、`Non_ascii_folder_names_travel_as_modified_utf7_when_utf8_accept_is_not_advertised`、`With_utf8_accept_enabled_folder_names_are_sent_as_utf8`、`Creating_a_folder_that_already_exists_is_treated_as_success`。

### 4.7 SEARCH

- 伺服器有 ESEARCH 時送 `UID SEARCH RETURN (ALL) …`，結果是遞增排序的 `UniqueIdSet`。
- `SearchQuery.HeaderContains("Message-ID", id)` 送 `HEADER Message-ID id`，**是子字串比對**：`re-seed-5@example.com`、`seed-5@example.community` 都會被 `seed-5@example.com` 找到。查證時一定要再抓 ENVELOPE 比對完全相同的 Message-ID。
- `SearchQuery.Uids(range)` 送 `UID 2:3`；`SentSince(date)` 送 `SENTSINCE`（Date 標頭）；`DeliveredAfter(date)` 送 **`SINCE` 同一天**（INTERNALDATE，包含當天，名稱容易誤會）；`NotSeen.And(Flagged)` 送 `UNSEEN FLAGGED`。
- `SearchAsync(SearchOptions.Count | Min | Max, query)` 送 `RETURN (COUNT MIN MAX)`，結果只有計數與最小最大值，不列 UID。

測試：`Message_id_header_search_is_a_substring_match_so_candidates_must_be_verified`、`Search_by_uid_range_date_and_flag_returns_ascending_uids_through_esearch`。

## 5. IMAP：失敗語意

### 5.1 連線還能不能用

**規則：任何例外之後先看 `client.IsConnected`。是 `false` 就丟棄目前的連線狀態，重新 `ConnectAsync`、`AuthenticateAsync`、`EnableAsync`、開啟資料夾（同一個 `ImapClient` 物件可以重用，但資料夾都已關閉）。**

| 例外 | 連線 |
|---|---|
| `ImapCommandException`（NO／BAD）、`FolderNotFoundException`、`AuthenticationException`、用戶端檢查擲出的 `InvalidOperationException`、`NotSupportedException`、`ServiceNotAuthenticatedException` | 仍可用 |
| 呼叫前就已取消的 token 造成的 `OperationCanceledException` | 仍可用（沒有任何 I/O） |
| `ImapProtocolException`、`IOException`、`SocketException`、`TimeoutException`、命令進行中取消造成的 `OperationCanceledException` | 已中斷，必須重新連線 |

測試：`Disconnected_client_object_can_connect_and_authenticate_again_but_folders_must_be_reopened`、`Token_cancelled_before_the_call_throws_without_touching_the_connection` 與下表各測試。

### 5.2 各種失敗

| 情況 | 例外 | 之後 | 伺服器端可能已生效 |
|---|---|---|---|
| 命令送達前斷線 | `ImapProtocolException`，`UnexpectedDisconnect`，"The IMAP server has unexpectedly disconnected." | 中斷 | 否 |
| 命令送達後、回覆前斷線 | **與上一列完全相同** | 中斷 | 是 |
| 回覆途中斷線 | 同上 | 中斷 | 是（抓取的部分結果只在事件中） |
| 伺服器停滯，`Timeout` 到期 | `TimeoutException` | 中斷 | 是 |
| 命令進行中取消 token | `OperationCanceledException`（`TaskCanceledException`） | 中斷；之後的呼叫擲出 `ServiceNotConnectedException` | 命令已送出就可能是 |
| 命令還沒送到伺服器就取消 | `OperationCanceledException` | 中斷 | 否 |
| 呼叫前 token 已取消 | `OperationCanceledException` | 仍可用 | 否 |
| 連線被拒 | `SocketException`，`ConnectionRefused` | 未連線 | 否 |

**取消不會讓協定串流錯亂**：MailKit 在命令進行中被取消時直接中斷連線，遲來的回覆不可能被下一個命令誤讀。代價是每次取消都要重新連線。

測試：`Lost_connection_around_a_store_throws_the_same_exception_whether_or_not_the_server_applied_it`、`Connection_cut_in_the_middle_of_a_reply_throws_the_same_protocol_exception`、`Server_stall_with_a_client_timeout_throws_timeout_exception_and_disconnects`、`Cancelling_a_command_in_flight_disconnects_so_the_stream_cannot_be_desynchronized`、`Cancelling_while_the_command_is_withheld_from_the_server_also_disconnects_and_has_no_effect`、`Token_cancelled_before_the_call_throws_without_touching_the_connection`、`Connection_refused_is_a_socket_exception_from_connect`。

### 5.3 NO、BAD、BYE

- NO：`ImapCommandException`，`Response = No`，`ResponseText`、`ErrorType`、`IsTransient`、`ResponseCodes`；連線仍可用。實測：`RENAME` 撞名是 `AlreadyExists`；資料夾已不存在（`NO [NONEXISTENT]`）是 `ErrorType = NotFound` 的 `ImapCommandException`，而以名稱查 LIST 找不到才是 `FolderNotFoundException`。
- 回應碼對應（重播腳本）：`[UNAVAILABLE]` → `TemporaryFailure`、可重試；`[INUSE]` → `InUse`、可重試；`[SERVERBUG]` → `ServerError`、不可重試。
- BAD：`ImapCommandException`，`Response = Bad`，`ErrorType = InvalidCommand`，不可重試；連線仍可用。
- BYE：`ImapProtocolException`，`ErrorType = ServerDisconnected`，訊息含伺服器文字；連線中斷。

測試：`No_response_throws_imap_command_exception_with_the_response_code_and_keeps_the_connection`、`Command_failures_are_classified_by_response_and_response_code`、`Bye_from_the_server_throws_protocol_exception_marked_server_disconnected`。

## 6. SMTP

### 6.1 連線、能力與驗證

- **EHLO 預設送出本機主機名稱**；設定 `client.LocalDomain` 改成產品決定的名稱。
- EHLO 之後 `Capabilities`（`Size`、`EightBitMime`、`Pipelining`、`Authentication`…）、`MaxSize`（`long`）、`AuthenticationMechanisms` 都已就緒。
- 以帳號密碼驗證時優先 PLAIN，沒有 PLAIN 用 LOGIN，**永遠不會用 XOAUTH2**；伺服器只提供 XOAUTH2 時擲出 `NotSupportedException`，不送任何 AUTH。
- XOAUTH2 的初始回應與 IMAP 相同，一行 `AUTH XOAUTH2 <base64>` 完成，沒有 334 往返。
- 驗證被拒：`AuthenticationException`，狀態碼在 `InnerException`（`SmtpCommandException`）中：535 不可重試，454 `IsTransient = true`。連線仍在、未驗證。

```csharp
using var client = new SmtpClient { LocalDomain = "client.example.com" };
await client.ConnectAsync(host, port, SecureSocketOptions.None, ct);
await client.AuthenticateAsync(new SaslMechanismOAuth2(address, accessToken), ct);
```

測試：`Ehlo_sends_the_machine_host_name_unless_local_domain_is_set`、`Capabilities_and_limits_come_from_the_ehlo_reply`、`Credentials_pick_the_strongest_common_password_mechanism_and_never_xoauth2`、`Credentials_fail_without_sending_anything_when_only_xoauth2_is_offered`、`Xoauth2_sends_user_and_bearer_token_as_the_initial_response_of_auth`、`Rejected_authentication_throws_authentication_exception_and_keeps_the_connection`。

### 6.2 寄送結果

成功時 `SendAsync` 回傳 `SmtpSendResult`：`StatusCode = Ok`、`ResponseText`（例如 "2.0.0 Ok: queued as MD000001"，可記錄供應者的佇列編號）、`AcceptedRecipients`（To、Cc、Bcc 全部）、`RejectedRecipients` 為空。

測試：`Successful_send_returns_an_smtp_send_result_with_status_text_and_every_accepted_recipient`。

### 6.3 收件者被拒

- 預設：任何收件者被拒就擲出 `SmtpCommandException`（`ErrorCode = RecipientNotAccepted`、`Command = RcptTo`、`Mailbox` 是**第一位**被拒的收件者），送出 `RSET`，**不送 DATA**，連線可繼續使用。有 PIPELINING 時所有 RCPT TO 已一起送出，讀完全部回覆才擲出；沒有時在第一位被拒的收件者就停止。
- MailDesk 的規則（任何收件者被拒就在內容送出前中止，並取得每一位收件者的結果）：

```csharp
sealed class AllOrNothingSendRequest(MimeMessage message, MailboxAddress sender, IReadOnlyList<MailboxAddress> recipients)
    : SmtpSendRequest(message, sender, recipients)
{
    private readonly List<(MailboxAddress Recipient, SmtpStatusCode Status)> _outcomes = [];

    public IReadOnlyList<(MailboxAddress Recipient, SmtpStatusCode Status)> Outcomes => _outcomes;

    public override void OnRecipientAccepted(MailboxAddress recipient, SmtpResponse response) => Record(recipient, response);

    public override void OnRecipientNotAccepted(MailboxAddress recipient, SmtpResponse response) => Record(recipient, response);

    private void Record(MailboxAddress recipient, SmtpResponse response)
    {
        _outcomes.Add((recipient, response.StatusCode));
        if (_outcomes.Count < recipients.Count) return;
        var rejected = _outcomes.Where(o => (int)o.Status >= 400).ToArray();
        if (rejected.Length > 0)
        {
            // 擲出 SmtpCommandException，MailKit 照樣送 RSET、不送 DATA
            throw new SmtpCommandException(SmtpErrorCode.RecipientNotAccepted, rejected[0].Status, rejected[0].Recipient,
                $"{rejected.Length} of {recipients.Count} recipients were rejected.");
        }
    }
}
```

  回呼在 DATA 之前依序呼叫（PIPELINING 開或關都一樣），測試以代理的逐字稿證明 RSET 之前沒有 DATA、伺服器沒有收到郵件。

- 相反地，要寄給其餘收件者並取得被拒清單：覆寫 `OnRecipientNotAccepted` 且不擲出，被拒者列在 `SendResult.RejectedRecipients`。

測試：`By_default_a_rejected_recipient_throws_sends_rset_and_never_sends_data`、`All_or_nothing_request_collects_every_rejection_and_aborts_before_data`、`Tolerant_request_sends_to_the_accepted_recipients_and_reports_each_rejection`。

### 6.4 各階段被拒

| 階段 | 狀態碼 | `ErrorCode` | `Command` | `ErrorType` | `IsTransient` |
|---|---|---|---|---|---|
| 歡迎訊息 | 554／421 | — | `Connect` | — | 421 為 true |
| EHLO（MailKit 改送 HELO 也被拒） | 550 | — | `Helo` | — | false |
| MAIL FROM | 550 | `SenderNotAccepted` | `MailFrom` | `Rejected` | false |
| MAIL FROM | 451 | `SenderNotAccepted` | `MailFrom` | `TemporaryFailure` | true |
| MAIL FROM 因大小 | 552 | `SenderNotAccepted` | `MailFrom` | `QuotaExceeded` | false |
| RCPT TO | 550 | `RecipientNotAccepted` | `RcptTo` | `Rejected` | false |
| RCPT TO | 450 | `RecipientNotAccepted` | `RcptTo` | `InUse` | true |
| DATA | 554 | `UnexpectedStatusCode` | `Data` | `Rejected` | false |
| DATA | 451 | `UnexpectedStatusCode` | `Data` | `TemporaryFailure` | true |
| 內容送完後 | 554 | `MessageNotAccepted` | `MessageData` | `Rejected` | false |
| 內容送完後 | 452 | `MessageNotAccepted` | `MessageData` | `QuotaExceeded` | **false** |

- 歡迎訊息與 EHLO 被拒時由 `ConnectAsync` 擲出 `SmtpCommandException`，連線中斷；其餘各階段連線都可繼續使用。
- **452 是 4xx，MailKit 卻判為不可重試**；重試判斷以狀態碼第一位數為準，不要只看 `IsTransient`。
- 大小超限在 MAIL FROM 被拒時歸類為「寄件者不被接受」，要從 552 或增強狀態碼 5.3.4 辨識。

測試：`Rejection_at_each_stage_is_a_command_exception_that_keeps_the_connection`、`Rejection_of_the_greeting_or_ehlo_fails_the_connect`、`Size_rejection_at_mail_from_is_reported_as_sender_not_accepted`。

### 6.5 結果不明

```csharp
SubmissionOutcome Classify(Exception? exception, RecordingProgress progress) => exception switch
{
    null => SubmissionOutcome.Sent,                                    // SendAsync 正常返回
    SmtpCommandException => SubmissionOutcome.NotSent,                 // 伺服器明確拒絕，包含內容送完之後被拒
    _ when progress.Reports.Count == 0 => SubmissionOutcome.NotSent,  // 內容還沒開始傳送
    _ => SubmissionOutcome.Unknown,                                    // 內容已開始傳送，無法確定伺服器有沒有收下
};

await client.SendAsync(message, ct, progress);   // progress 是 ITransferProgress，記錄 Report(bytes, total)
```

| 情況 | 例外 | 進度 | 分類 | 伺服器實際狀態 |
|---|---|---|---|---|
| DATA 的 354 之前斷線 | `SmtpProtocolException`，`Command = Data`，`UnexpectedDisconnect` | 無 | 確定未寄出 | 沒有郵件 |
| 內容送到一半斷線 | **`IOException`**（寫入失敗，不會包成 `SmtpProtocolException`） | 有 | 不明 | 沒有郵件 |
| 內容送完、最終回覆前斷線 | `SmtpProtocolException`，`Command = MessageData`，`UnexpectedDisconnect` | 等於總大小 | 不明 | **完整收到** |
| 最終回覆前停滯，`Timeout` 到期 | `TimeoutException` | 有 | 不明 | 之後仍接受了郵件 |
| 等待最終回覆時取消 | `OperationCanceledException` | 有 | 不明 | 已完整收到 |
| 連線被拒 | `SocketException` | 無 | 確定未寄出 | — |

以上斷線、逾時與取消之後 `IsConnected` 都是 `false`。「不明」一律不自動重送（第 9.4 節）。

測試：`Drop_before_the_data_reply_is_a_protocol_exception_for_data_and_certainly_not_sent`、`Drop_in_the_middle_of_the_body_is_also_unknown_to_the_client_although_nothing_was_delivered`、`Drop_after_the_complete_body_is_a_protocol_exception_for_message_data_and_the_outcome_is_unknown`、`Stall_before_the_final_reply_times_out_while_the_server_goes_on_to_accept_the_message`、`Cancelling_while_waiting_for_the_final_reply_disconnects_and_leaves_the_outcome_unknown`、`Successful_send_is_certainly_sent`、`Connection_refused_is_a_socket_exception_from_connect`。

### 6.6 信封、Bcc 與 MailKit 對內容做的事

- 明確信封：`SendAsync(message, sender, recipients, ct)`（或 `new SmtpSendRequest(message, sender, recipients)`）的 MAIL FROM 與 RCPT TO 完全取自參數，標頭與內容不變。
- 由標頭推得收件者時，Bcc 收件者會收到 RCPT TO，但 **Bcc 標頭不會出現在傳送的內容中**；傳入的 `MimeMessage` 仍保有 Bcc，序列化結果不變。
- MailKit 不新增 Message-ID 或 Date；LF 換行轉成 CRLF；行首的點只在線路上加倍（伺服器收到的內容與原文相同）。
- 伺服器有 8BITMIME 時，8 位元內容原樣送出並在 MAIL FROM 加上 `BODY=8BITMIME`；**沒有 8BITMIME 時，MailKit 直接把傳入物件的 8 位元部分改成 base64**；任何一行超過 998 位元組時，即使有 8BITMIME 也改成 quoted-printable。
- PIPELINING：MAIL FROM 與所有 RCPT TO 一起送出再讀回覆，DATA 等回覆讀完才送。
- SIZE：MAIL FROM 帶 `SIZE=n`，但 **MailKit 不檢查伺服器宣告的上限**，超過也照送；要在送出前自己比較 `client.MaxSize`。

測試：`Explicit_envelope_replaces_the_header_addresses_and_leaves_the_content_unchanged`、`Bcc_recipients_get_rcpt_to_but_the_bcc_header_is_not_transmitted_or_removed_from_the_message`、`Mailkit_adds_no_message_id_or_date_and_converts_bare_line_feeds_to_crlf`、`Seven_bit_frozen_bytes_reach_the_server_unchanged_and_dot_stuffing_exists_only_on_the_wire`、`Eight_bit_content_is_kept_and_declared_with_body_8bitmime_when_the_server_supports_it`、`Eight_bit_content_is_reencoded_in_place_when_the_server_lacks_8bitmime`、`Lines_longer_than_998_bytes_are_reencoded_even_when_the_server_supports_8bitmime`、`Pipelining_sends_mail_from_and_every_rcpt_to_before_reading_replies_and_data_separately`、`Size_is_declared_in_mail_from_but_mailkit_does_not_enforce_the_advertised_limit`。

### 6.7 凍結的位元組

- `ISendRequest.Message` 是 `MimeMessage`，`SmtpClient` 沒有接受資料流的寄送方法；凍結的位元組必須 `MimeMessage.Load` 後才能寄送。MimeKit 5 的解析器逐位元組保留原文，所以只要凍結的內容是規範形式（第 0 節第 4 點），線路上與寄件副本中的位元組都等於凍結的位元組。
- 建議做法：凍結前把每個部分的傳輸編碼設成 quoted-printable 或 base64、明確設定 Date 與以寄件者網域產生的 Message-ID、不放 Bcc 標頭（Bcc 只存在信封快照中）、以 `NewLineFormat.Dos` 序列化；寄送與附加寄件副本時各自從凍結的位元組重新 `Load`，不要共用同一個 `MimeMessage` 物件。

```csharp
MimeMessage forSmtp = MimeMessage.Load(new MemoryStream(frozenBytes), ct);
await client.SendAsync(forSmtp, envelopeSender, envelopeRecipients, ct);

MimeMessage forSent = MimeMessage.Load(new MemoryStream(frozenBytes), ct);   // 不用已送出的物件
await sentFolder.AppendAsync(new AppendRequest(forSent, MessageFlags.Seen), ct);
```

測試：`Canonical_frozen_bytes_are_identical_on_the_smtp_wire_and_in_the_sent_folder`（上面整段流程，伺服器不支援 8BITMIME 也成立）、`Messages_can_only_be_sent_as_mime_message_objects_not_as_a_stream_of_frozen_bytes`、`Seven_bit_frozen_bytes_reach_the_server_unchanged_and_dot_stuffing_exists_only_on_the_wire`、`Message_parsed_from_frozen_bytes_is_stored_byte_for_byte`。

## 7. MimeKit 5

- 解析後重新序列化逐位元組相同，包含不常見的格式（小寫標頭、折行、行尾空白、preamble 與 epilogue）與被截斷、缺少結束分界的郵件。換行依 `FormatOptions.NewLineFormat` 決定，要完全相同就必須用與輸入相同的換行；依 MimeKit 文件，`FormatOptions.Default` 的換行與平台有關（未在其他平台驗證），序列化時一律明確指定。
- `BodyBuilder` 的結構是 `mixed(alternative(text/plain, related(text/html, image)), attachment)`。
- Unicode 檔名預設是 RFC 2231（`filename*=utf-8''…`）。要給舊版用戶端 RFC 2047 時，必須在參數本身設定 `Parameter.EncodingMethod`；寫出時的 `FormatOptions.ParameterEncodingMethod` 對已設定的標頭無效（標頭在設定值的當下就已編碼）。較長的檔名會拆成兩個 encoded-word 並在引號內折行，MimeKit 讀回來仍正確。
- 繁體中文顯示名稱與主旨編碼成 `=?utf-8?b?…?=`，標頭全部是 ASCII，讀回來不變。
- `new MimeMessage()` 在建構時就產生 Date 與 Message-ID（以本機主機名稱為網域）；`MimeUtils.GenerateMessageId("example.com")` 產生不含角括號、以指定網域結尾的值。
- 套件：`MimeKit.Core` 5.0.0.0 組件，MailKit 與 MimeKit.Core 都不參考 BouncyCastle；`MimeParser` 是新解析器（基底型別是 `object`），舊的叫 `LegacyMimeParser`。

```csharp
var builder = new BodyBuilder { TextBody = "純文字版本", HtmlBody = "<p>HTML 版本 <img src=\"cid:logo\"></p>" };
MimeEntity image = builder.LinkedResources.Add("logo.png", imageBytes, ContentType.Parse("image/png"));
image.ContentId = "logo@example.com";
builder.Attachments.Add("季度報告.pdf", pdfBytes, ContentType.Parse("application/pdf"));
message.Body = builder.ToMessageBody();
message.MessageId = MimeUtils.GenerateMessageId(senderDomain);
```

測試：`Parsed_message_reserializes_byte_for_byte_including_unusual_formatting`、`Truncated_message_without_the_closing_boundary_round_trips_too`、`Line_endings_follow_the_format_options_so_exact_round_trip_needs_the_input_line_ending`、`Body_builder_nests_alternative_and_related_inside_mixed_with_an_inline_image_and_a_unicode_attachment`、`Unicode_file_names_use_rfc2231_and_rfc2047_must_be_chosen_on_the_parameter_itself`、`Traditional_chinese_display_names_and_subjects_are_encoded_as_utf8_base64_words_and_decode_back`、`New_message_gets_a_date_and_a_message_id_with_the_local_host_name_at_construction`、`Mimekit_core_is_the_assembly_and_neither_library_references_bouncy_castle`。

## 8. 失敗對照表

分類依協定決策的錯誤類別：驗證、網路、政策、伺服器、協定、資料。「可重試」指同步執行者以退避自動重試；「查證後」指必須先查明伺服器狀態再決定。

| 情況 | 例外 | 之後的用戶端 | 伺服器端可能已生效 | 類別 | 可重試 |
|---|---|---|---|---|---|
| IMAP／SMTP 連線被拒 | `SocketException`（`ConnectionRefused`） | 未連線 | 否 | 網路 | 是 |
| IMAP 密碼錯誤、權杖被拒 | `AuthenticationException` | 連線中、未驗證 | 否 | 驗證 | 否（重新取得權杖後可再試；密碼錯誤需使用者） |
| IMAP 伺服器不支援的機制 | `AuthenticationException` | 連線中 | 否 | 驗證 | 否（設定錯誤） |
| SMTP 只提供 XOAUTH2 卻用密碼 | `NotSupportedException` | 連線中 | 否 | 驗證 | 否 |
| SMTP 驗證 535／454 | `AuthenticationException`（內含 `SmtpCommandException`） | 連線中、未驗證 | 否 | 驗證 | 535 否；454 是 |
| 驗證途中斷線 | `ImapProtocolException`（`UnexpectedDisconnect`） | 中斷 | 否 | 網路 | 是 |
| 命令送達前斷線 | `ImapProtocolException`（`UnexpectedDisconnect`） | 中斷 | 否，但無法和下一列區分 | 網路 | 查證後 |
| 命令送達後回覆遺失 | `ImapProtocolException`（`UnexpectedDisconnect`） | 中斷 | 是 | 網路 | 查證後 |
| 回覆途中斷線 | `ImapProtocolException`（`UnexpectedDisconnect`） | 中斷 | 是 | 網路 | 查證後（抓取類可直接重做） |
| 伺服器停滯，`Timeout` 到期 | `TimeoutException` | 中斷 | 是 | 網路 | 查證後 |
| 命令進行中取消 | `OperationCanceledException` | 中斷 | 是 | （使用者或關機） | 查證後 |
| 呼叫前已取消 | `OperationCanceledException` | 連線中 | 否 | — | — |
| IDLE 中斷線 | `ImapProtocolException` | 中斷 | — | 網路 | 是 |
| IDLE 中連線停滯 | 不會有例外；`IdleAsync` 由看門狗取消 abort token 時 `OperationCanceledException`；`ImapIdleSession` 取消後不結束，須 `DisconnectAsync` 並放棄該工作 | 中斷 | — | 網路 | 是 |
| NO `[ALREADYEXISTS]`（RENAME） | `ImapCommandException`（`AlreadyExists`） | 連線中 | 否 | 資料 | 否 |
| NO `[NONEXISTENT]` | `ImapCommandException`（`NotFound`） | 連線中 | 否 | 資料 | 否 |
| 資料夾不存在（LIST 查無） | `FolderNotFoundException` | 連線中 | 否 | 資料 | 否 |
| APPEND `[TRYCREATE]` | `FolderNotFoundException` | 連線中 | 否 | 資料 | 建立資料夾後可再試 |
| NO `[UNAVAILABLE]`／`[INUSE]` | `ImapCommandException`（`IsTransient = true`） | 連線中 | 否 | 伺服器 | 是 |
| NO `[SERVERBUG]` | `ImapCommandException`（`ServerError`） | 連線中 | 否 | 伺服器 | 否 |
| BAD | `ImapCommandException`（`InvalidCommand`） | 連線中 | 否 | 協定 | 否（程式錯誤） |
| BYE | `ImapProtocolException`（`ServerDisconnected`） | 中斷 | 視命令而定 | 伺服器 | 是 |
| 單一標頭超過上限 | `FormatException`（`GetMessageAsync`）；摘要標頭靜默為空 | 連線中 | 否 | 資料 | 放寬上限後 |
| 同一連線同時兩個命令 | `InvalidOperationException` | 連線中 | 否 | （程式錯誤） | — |
| SMTP 歡迎訊息或 EHLO 被拒 | `SmtpCommandException`（`Connect`／`Helo`） | 中斷 | 否 | 伺服器（421）／政策 | 421 是；554、550 否 |
| SMTP MAIL FROM、RCPT TO、DATA 被拒 | `SmtpCommandException` | 連線中 | 否（確定未寄出） | 政策（5xx）／伺服器（4xx） | 依狀態碼第一位數 |
| SMTP 內容送完後被拒 | `SmtpCommandException`（`MessageNotAccepted`） | 連線中 | 否（確定未寄出） | 政策／伺服器 | 依狀態碼第一位數（452 也是 4xx） |
| SMTP 354 之前斷線 | `SmtpProtocolException`（`Data`） | 中斷 | 否（確定未寄出） | 網路 | 是 |
| SMTP 內容送到一半斷線 | `IOException` | 中斷 | 不明 | 網路 | **否（結果待確認）** |
| SMTP 內容送完、最終回覆前斷線 | `SmtpProtocolException`（`MessageData`） | 中斷 | 是 | 網路 | **否（結果待確認）** |
| SMTP 最終回覆前逾時 | `TimeoutException` | 中斷 | 是 | 網路 | **否（結果待確認）** |
| SMTP 等待最終回覆時取消 | `OperationCanceledException` | 中斷 | 是 | — | **否（結果待確認）** |

## 9. 建議寫法

### 9.1 每個帳號一條命令連線加一條 IDLE 連線

- 兩個 `ImapClient` 物件，各自由一個序列化的執行者使用；事件處理常式只記錄資料，不下命令。
- IDLE 連線：開啟收件匣（有 QRESYNC 時先 ENABLE，未經請求的旗標更新才帶 UID），以 `IdleAsync` 加兩個期限重複進入 IDLE：

  ```csharp
  while (true)
  {
      // done 到期時正常送出 DONE（重新整理 IDLE）；事件處理常式收到新信時也可以提早取消 done
      using var done = new CancellationTokenSource(refreshInterval);
      // abort 稍晚到期：DONE 之後一直沒有回應，代表連線已失效，取消會中斷連線並擲出 OperationCanceledException
      using var abort = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
      abort.CancelAfter(refreshInterval + grace);
      await idleClient.IdleAsync(done.Token, abort.Token);
      // 處理期間記錄的變化（通知命令連線去抓取），然後回到迴圈
  }
  ```

  `OperationCanceledException` 而且 `shutdown` 沒有被取消，就代表看門狗觸發：重新連線。`refreshInterval` 不超過 9 分鐘。
- `ImapIdleSession` 的批次與輪詢退回很方便，但它在連線失效時無法可靠地結束（第 3.9 節）；若仍要使用，看門狗觸發時必須 `DisconnectAsync` 並放棄那個等待中的工作，改用新的 `ImapClient`。
- 收到變化後，IDLE 連線只負責通知；實際的抓取交給命令連線，或在 IDLE 連線上處理完再進入下一次 IDLE。

測試：`Idle_with_a_done_deadline_and_a_later_abort_deadline_ends_normally_or_drops_a_stalled_connection`、`Stalled_connection_during_idle_goes_unnoticed_and_done_waits_until_the_cancellation_token_aborts`、`Cancelled_idle_session_on_a_stalled_connection_does_not_complete_until_the_client_is_disconnected`、`Two_clients_for_the_same_account_run_commands_concurrently`。

### 9.2 IDLE 中要下命令

同一條連線上：取消 done token（`IdleAsync`）或讓 `WaitForChangesAsync` 返回，等它結束，再下命令，之後重新進入 IDLE。**不要用 cancellation token 結束 IDLE**，那會中斷連線。不同連線之間不需要協調，命令連線隨時可以工作。

測試：`Commands_on_an_idling_client_throw_until_idle_is_ended`、`Cancelling_idle_through_the_cancellation_token_drops_the_connection`、`Idle_reports_new_mail_flag_changes_and_expunges_made_on_a_command_connection`。

### 9.3 安全取消

- 命令進行中取消一定中斷連線，所以使用者取消時：讓還沒送出的意圖留在日誌中不執行；已經送出的意圖標成「結果待確認」，重新連線後依第 9.4 節查證。
- 關機時先讓 IDLE 以 done token 結束，再 `DisconnectAsync(true)`；只有逾時才取消 token。
- 用 `client.Timeout` 限制單一命令的等待；IDLE 期間 `Timeout` 不適用，靠看門狗。

### 9.4 結果不明時的查證（不重送）

**MOVE**（回覆遺失、逾時或取消）：重新連線、開啟來源資料夾，先確認 UIDVALIDITY 沒有變，再查：

```csharp
IList<UniqueId> stillInSource = await source.SearchAsync(SearchQuery.Uids([uid]), ct);
await destination.OpenAsync(FolderAccess.ReadOnly, ct);
IList<UniqueId> candidates = await destination.SearchAsync(SearchQuery.HeaderContains("Message-ID", messageId), ct);
IList<IMessageSummary> verified = await destination.FetchAsync(candidates, MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope, ct);
bool moved = stillInSource.Count == 0 && verified.Any(s => s.Envelope?.MessageId == messageId);
```

來源沒有、目的地有 → 已完成，採用目的地的 UID；兩邊都有 → 複製完成但刪除未完成（退回路徑中斷），只需補做刪除；只有來源有 → 未執行，可重做；兩邊都沒有 → 交給下一次完整同步。

**APPEND**（包含寄件副本）：重新連線，在目的資料夾以 Message-ID 搜尋並以 ENVELOPE 核對；找到就採用該 UID，找不到才附加。Message-ID 必須是 MailDesk 產生且唯一的值。

**SMTP 提交**：依第 6.5 節分類。「確定未寄出」可依狀態碼決定是否重試；「不明」進入「結果待確認」，不自動重送：若供應者會自動保存寄件副本，可在寄件備份中以 Message-ID 查證（查得到代表已被接受）；查不到也不能斷定未寄出，交由使用者決定。

測試：`Lost_move_reply_is_resolved_by_looking_for_the_uid_in_the_source_and_the_message_id_in_the_destination`、`Lost_append_reply_is_resolved_by_searching_the_message_id_instead_of_appending_again`、`Message_id_header_search_is_a_substring_match_so_candidates_must_be_verified`、第 6.5 節各測試。

## 10. 無法以這套基礎設施驗證的事項

- **TLS**：容器、代理與 SMTP 伺服器都是純文字；`SslOnConnect`、`StartTls`、憑證驗證、`ServerCertificateValidationCallback`、TLS 下 IDLE 的取消行為（文件提到 `SslStream` 無法輪詢）都沒有驗證。
- **真實 OAuth**：只驗證了 XOAUTH2 與 OAUTHBEARER 的線路格式和 Gmail 風格的錯誤挑戰（重播腳本）；權杖取得與刷新、Microsoft 與 Google 實際接受的格式（包括 OAUTHBEARER 的 `port=-1`）未驗證。
- **供應者特例**：Gmail 只驗證了重播腳本中的擴充屬性；Gmail 標籤操作、`\All` 的實際行為、Microsoft 365、iCloud（決策中提到要停用 QRESYNC）、Yahoo 的 MESSAGELIMIT、Cyrus 的 `UIDNEXT-1` 問題、COPYUID 錯配等都沒有真實伺服器可測。
- **伺服器真的沒有某個擴充**：代理只隱藏宣告，Dovecot 仍照自己的能力行事（例如仍送 COPYUID）。「伺服器不送回應碼」或「伺服器拒絕某命令語法」只能用重播腳本模擬，本次只對 UTF8=ACCEPT 與部分回應碼做了。
- **IDLE 的長時間行為**：Dovecot 的閒置通知間隔、伺服器自動登出的時間、NAT／防火牆切斷閒置連線的時間都未驗證；`RefreshInterval` 只以毫秒級的設定驗證會重送。
- **命令長度上限**：5000 個 UID 的單一命令只對 Dovecot 驗證。
- **SMTP 伺服器**是行程內的腳本伺服器：不檢查 SIZE、不支援 CHUNKING、SMTPUTF8、DSN、STARTTLS，`PreferSendAsBinaryData`、`SmtpUtf8AddressException` 與 DSN 參數都沒有驗證；真實供應者對 Bcc、Message-ID 改寫、自動寄件副本的行為未驗證。
- **同步 API**：只驗證非同步 API；`SyncRoot` 的鎖定行為只依文件描述。
- **COMPRESS=DEFLATE**：代理無法解讀壓縮資料，未驗證。
- **登入後的自動命令能否關閉**：沒有在公開 API 中找到選項，但沒有閱讀原始碼確認。
- **`ImapFolder.EncodedName`** 等取得原始 modified UTF-7 名稱的方式未驗證（舊版的資料夾識別碼需要它）。
- **`ImapIdleSession` 在失效連線上的長期行為**：取消後的等待在中斷連線之後何時結束並不確定，只確認了取消本身不會結束它。

## 附錄：測試類別對照

| 主題 | 測試類別（測試數） |
|---|---|
| IMAP 連線與能力 | `ImapCapabilityTests`（9）、`ImapAuthenticationTests`（11）、`ImapConcurrencyTests`（3） |
| 開啟資料夾與 UIDVALIDITY | `ImapFolderOpenTests`（3） |
| QRESYNC／CONDSTORE／兩者皆無 | `ImapQuickResyncTests`（6）、`ImapCondStoreTests`（3）、`ImapPlainUidSyncTests`（3） |
| 抓取摘要 | `ImapFetchTests`（5） |
| 按部分下載、字元集、超長標頭 | `ImapBodyDownloadTests`（14，含 `CodePageEncodings` 在測試開始前記錄的結果） |
| IDLE 與輪詢 | `ImapIdleTests`（15）、`ImapPollingTests`（2） |
| 旗標、MOVE、COPY、EXPUNGE、APPEND、資料夾、SEARCH | `ImapFlagTests`（4）、`ImapMoveCopyTests`（8）、`ImapExpungeTests`（3）、`ImapAppendTests`（7）、`ImapFolderTests`（4）、`ImapSearchTests`（2） |
| IMAP 失敗語意 | `ImapFailureTests`（16） |
| SMTP | `SmtpConnectionTests`（8）、`SmtpSendTests`（11）、`SmtpContentTests`（7）、`SmtpFailureTests`（18） |
| MimeKit 5 | `MimeKitTests`（8） |
