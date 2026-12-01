# 協定測試基礎設施使用說明

本文說明 [`tests/MailDesk.ProtocolTesting`](../../tests/MailDesk.ProtocolTesting/) 提供的協定測試工具，以及 [`tests/MailDesk.Integration.Tests`](../../tests/MailDesk.Integration.Tests/) 中示範用法的整合測試。之後的同步、郵件操作、草稿同步與寄送測試都建立在這些工具上。

## 組成

| 元件 | 型別 | 用途 |
|------|------|------|
| 真實 IMAP 伺服器 | `DovecotServer`、`ImapTestAccount` | 以 Testcontainers 啟動 Dovecot，提供 CONDSTORE、QRESYNC、IDLE、MOVE、UIDPLUS、SPECIAL-USE 等擴充的真實行為 |
| 故障注入代理 | `FaultProxy`、`ProxyRule`、`ProxyAction`、`ProxyTranscript` | 架在用戶端與伺服器之間，在指定的協定節點斷線、延遲或停滯，隱藏伺服器能力，並記錄對話逐字稿 |
| 可編寫行為的 SMTP 伺服器 | `ScriptedSmtpServer`、`SmtpServerOptions`、`SmtpStage`、`ReceivedSmtpMessage` | 行程內的 SMTP 伺服器，保存收到的郵件，可在任何節點拒絕、斷線或延遲回覆 |
| 腳本重播 IMAP 伺服器 | `ScriptedImapServer`、`ImapScript`、`ImapScriptMismatchException` | 依寫好的對話腳本重播，重現容器做不到的供應者行為（Gmail 擴充、伺服器特例） |
| 資料準備工具 | `TestMessageBuilder`、`TestMessage`、`ImapSeeder` | 產生可重現的測試郵件；不經過代理直接對伺服器附加、搬移、刪除郵件與資料夾 |

所有伺服器與代理都只監聽 `127.0.0.1` 的臨時連接埠；Dovecot 容器的連接埠也只對應到本機。

## 執行

```powershell
dotnet test --project tests/MailDesk.Integration.Tests
```

- 需要 Docker（Linux 容器）。容器在整個測試執行期間只啟動一次（組件層級的 `DovecotFixture`），測試之間以各自的新帳號隔離，不重新啟動容器。
- Docker 無法使用時，每個測試都會失敗並顯示「Docker is not available, so the IMAP test server cannot be started...」，不會默默略過。
- 第一次執行會下載 Dovecot 映像檔與 Testcontainers 的 Ryuk 容器映像檔。Ryuk 是 Testcontainers 的保險機制：測試行程異常結束時由它移除容器，正常結束後約十秒自行退出。
- 篩選測試請用 Microsoft Testing Platform 的選項，例如 `--filter-class "*ImapFaultProxyTests"`、`--filter-method "*Lost_reply*"`。

### Testcontainers 設定檔的相容問題

Testcontainers for Java 會在使用者目錄的 `.testcontainers.properties` 寫入 `docker.host=npipe\:////./pipe/dockerDesktopLinuxEngine` 這類以 Java 規則跳脫的值。Testcontainers for .NET 讀取時不處理跳脫，尋找 Docker 端點時會擲出「This operation is not supported for a relative URI」。`DovecotServer` 在環境變數 `DOCKER_HOST` 尚未設定、而該值帶有跳脫字元時，會把它還原成 `npipe://./pipe/dockerDesktopLinuxEngine` 並只設定給測試行程；使用者的設定檔不會被修改。已經設定 `DOCKER_HOST` 時以環境變數為準。

## 真實 IMAP 伺服器

```csharp
public sealed class MyTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Example()
    {
        // 每個測試都用新帳號：任何使用者名稱搭配固定密碼都能登入，各自得到只有特殊用途資料夾的空信箱
        ImapTestAccount account = fixture.CreateAccount();
        using ImapClient client = await account.ConnectAsync(_cancellationToken);
    }
}
```

- 映像檔：`dovecot/dovecot:2.4.5@sha256:6b9904b24238f93539a54e409a0b93afe19fe03775844102a17b45a79e2d4ff5`（Dovecot 2.4.5，常數 `DovecotServer.Image`）。
- 設定檔是 [`Imap/dovecot.conf`](../../tests/MailDesk.ProtocolTesting/Imap/dovecot.conf)，以 Dovecot 2.4 的語法撰寫，啟動時取代映像檔內建的整份設定：只開 IMAP、不啟用 TLS、允許純文字登入（PLAIN 與 LOGIN），固定密碼 `maildesk-test`（常數 `DovecotServer.Password`）。
- 登入失敗不延遲回覆（`auth_failure_delay = 0`），所有來源都列為受信任網路（`login_trusted_networks`），因此不套用同一個 IP 的遞增懲罰延遲。所有測試連線都來自同一個 IP，否則一個驗證失敗的測試會讓同時執行的其他測試每次登入都多等好幾秒。
- 每個帳號自動擁有 Drafts、Sent、Trash、Junk、Archive，LIST 會帶出對應的 SPECIAL-USE 屬性。
- 郵件存放在容器內的 tmpfs（`/srv/vmail`），不寫入主機，也不會留下 volume。
- 登入後伺服器宣告的能力（2.4.5 實測）：

  ```text
  IMAP4rev1 SASL-IR LOGIN-REFERRALS ID ENABLE IDLE SORT SORT=DISPLAY THREAD=REFERENCES THREAD=REFS
  THREAD=ORDEREDSUBJECT MULTIAPPEND URL-PARTIAL CATENATE UNSELECT CHILDREN NAMESPACE UIDPLUS LIST-EXTENDED
  I18NLEVEL=1 CONDSTORE QRESYNC ESEARCH ESORT SEARCHRES WITHIN CONTEXT=SEARCH LIST-STATUS BINARY MOVE REPLACE
  SNIPPET=FUZZY PREVIEW=FUZZY PREVIEW SPECIAL-USE STATUS=SIZE SAVEDATE COMPRESS=DEFLATE INPROGRESS NOTIFY LITERAL+
  ```

### 更新映像檔

1. 查詢新版本的標籤與 manifest list 摘要：`docker buildx imagetools inspect dovecot/dovecot:<版本>`，取 `Digest` 那一行。
2. 修改 `DovecotServer.Image` 的標籤與摘要，並把設定檔的 `dovecot_config_version`、`dovecot_storage_version` 改成新版本。
3. 在新映像檔中檢查設定沒有錯誤或過時的項目（Git Bash 需加上 `MSYS_NO_PATHCONV=1`）：

   ```powershell
   docker run --rm --entrypoint doveconf `
     -v "${PWD}/tests/MailDesk.ProtocolTesting/Imap/dovecot.conf:/etc/dovecot/dovecot.conf:ro" `
     dovecot/dovecot:<版本>@sha256:<摘要> -n
   ```

4. 連續執行整合測試三次，確認能力清單與所有測試都通過。Dovecot 2.3 與 2.4 的設定語法差異很大，不要沿用舊版本的設定片段。

## 故障注入代理

```csharp
await using FaultProxy proxy = FaultProxy.Start(fixture.Server.Host, fixture.Server.Port, ProxyProtocol.Imap);
ProxyRule rule = proxy.AddRule(new ProxyRule("UID MOVE", ProxyAction.CutBeforeCommand));
using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);

// ……執行會送出 UID MOVE 的操作，用戶端會看到連線中斷……
await rule.Fired;
```

### 規則

- 比對對象是不含 tag 的命令文字，例如 `UID MOVE 3 Trash`。`new ProxyRule("UID MOVE", …)` 比對以這些字開頭的命令（不分大小寫，後面接空白或結束），因此 `"EXPUNGE"` 只會比對一般的 EXPUNGE，不會比對 `UID EXPUNGE`。也可以傳入 `Func<string, bool>` 自訂條件。
- `Occurrence`：第幾次符合時觸發（預設 1，例如「第二個 APPEND」設為 2）。`Repeat = true`：之後每次符合都觸發。`ConnectionId`：只作用在指定連線（依接受順序從 1 起算），預設為任何連線。
- 規則只計算加入之後送出的命令；所有符合條件的規則都會累計次數，但一個命令只執行第一條到期規則的動作。
- `rule.Fired` 在動作生效時完成：斷線類在兩端都關閉之後，延遲與停滯類在開始延遲或停滯時。等它完成再檢查伺服器狀態或取消用戶端的操作，不需要任何等待時間。
- IMAP literal（`{n}` 與 `{n+}`）會被追蹤，literal 內容不會被誤認為命令。同步 literal 會等伺服器回覆「+」才讀取內容；伺服器直接以 tagged 回應拒絕時，代理不會吞掉下一個命令。IDLE 之後的 `DONE` 與 AUTHENTICATE 的回應也不會被當成新命令。
- SMTP 模式下比對整行命令；郵件內容不比對，但內容結尾的單獨一個 `.` 視為可比對的命令，`new ProxyRule(".", ProxyAction.CutBeforeReply)` 就是「內容送完、最終回覆遺失」。

### 動作

| 動作 | 效果 |
|------|------|
| `ProxyAction.CutBeforeCommand` | 命令送到伺服器之前斷線，伺服器完全沒看到這個命令 |
| `ProxyAction.CutBeforeReply` | 命令照常送達，代理扣住伺服器的整個回覆，等伺服器回覆完畢（tagged 回應、續行請求或 SMTP 最後一行）才斷線：伺服器做完了，用戶端不知道 |
| `ProxyAction.CutAfterReplyLines(n)` | 轉送回覆的前 n 行後斷線；IMAP 的一行指一個完整回應（含其中的 literal） |
| `ProxyAction.DelayCommand(t)` | 延遲 t 才把命令送到伺服器 |
| `ProxyAction.DelayReply(t)` | 回覆的第一行到達後延遲 t 才開始轉送 |
| `ProxyAction.StallBeforeCommand` | 命令不送出，連線保持開啟但兩個方向都不再轉送，用來演練用戶端逾時 |
| `ProxyAction.StallBeforeReply` | 命令照常送達，從回覆的第一行起兩個方向都不再轉送 |
| `ProxyAction.StallAfterReplyLines(n)` | 轉送回覆的前 n 行後兩個方向都不再轉送（回覆不足 n 行時轉送完整回覆後停止）；對 IDLE 設為 1 就是「進入 IDLE 後連線悄悄失效」 |

斷線時代理會同時關閉用戶端與伺服器兩端的 socket，用戶端看到的是對方關閉連線。

### 回覆遺失的情境

```csharp
ProxyRule rule = proxy.AddRule(new ProxyRule("APPEND", ProxyAction.CutBeforeReply) { Occurrence = 2 });
using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
await client.Inbox.AppendAsync(first.ToAppendRequest(), _cancellationToken);
Exception? error = await Record.ExceptionAsync(() => client.Inbox.AppendAsync(second.ToAppendRequest(), _cancellationToken));
await rule.Fired;

// 不經過代理檢查伺服器的實際狀態：第二封信其實已經存進去了
await using ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken);
FolderState inbox = await seeder.GetFolderStateAsync("INBOX", _cancellationToken);
```

### 隱藏能力

```csharp
proxy.HideCapabilities("QRESYNC", "CONDSTORE", "MOVE", "UIDPLUS");
```

從歡迎訊息、`* CAPABILITY` 回應與 `[CAPABILITY ...]` 回應碼中移除這些能力，讓用戶端對同一台真實伺服器走退回路徑。例如隱藏 MOVE 後，MailKit 的搬移改用 `UID COPY`、`UID STORE` 與 `UID EXPUNGE`；隱藏 `LITERAL+` 會讓用戶端改用同步 literal。只支援 IMAP。

隱藏的只是宣告，伺服器本身的行為不變：例如隱藏 UIDPLUS 後 Dovecot 仍會回傳 `[COPYUID ...]`（MailKit 在沒有宣告時忽略它）。要演練「伺服器真的不送這些回應碼」，請改用重播腳本。

### 逐字稿

`proxy.Transcript` 是受測用戶端的視角：用戶端送出的每一行（即使被代理攔下），以及用戶端實際收到的每一行（改寫之後）。每筆紀錄有連線編號、方向、種類（命令、一般行、literal）與文字。

- 密碼與驗證資料一律遮蔽為 `***`：IMAP 的 `LOGIN` 密碼、`AUTHENTICATE` 的初始回應與後續回應、SMTP 的 `AUTH`。
- literal 與 SMTP 郵件內容在文字中只記為 `<literal N bytes>`。
- `ClientCommands(connectionId)` 回傳用戶端送出的命令文字（IMAP 不含 tag），方便斷言：

```csharp
Assert.DoesNotContain("EXPUNGE", proxy.Transcript.ClientCommands());
Assert.Contains(proxy.Transcript.ClientCommands(), c => c.StartsWith("UID EXPUNGE", StringComparison.Ordinal));
```

## SMTP 伺服器

```csharp
await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start(new SmtpServerOptions { Pipelining = false });
smtp.RejectRecipient("nobody@example.net", 550, "5.1.1 No such user");
smtp.RejectRecipient("busy@example.net", 450, "4.2.1 Mailbox busy, try later");
smtp.DropAt(SmtpStage.EndOfData);

using var client = new SmtpClient();
await client.ConnectAsync(smtp.Host, smtp.Port, SecureSocketOptions.None, _cancellationToken);
await client.AuthenticateAsync("sender@example.com", "secret", _cancellationToken);

ReceivedSmtpMessage received = await smtp.MessageReceived;   // 內容完整收到時完成，此時尚未送出最終回覆
SmtpStage stage = await smtp.ConnectionDropped;               // 依設定斷線且 socket 已關閉時完成
```

- 預設接受任何帳號密碼與任何郵件。`SmtpServerOptions` 決定 EHLO 宣告的 `SIZE`、`8BITMIME`、`PIPELINING` 與 AUTH 機制（PLAIN、LOGIN、XOAUTH2）。
- `ReceivedSmtpMessage` 保存信封寄件者、被接受的收件者、`Data`（DATA 與結尾 `.` 之間的內容，已還原行首的點）、驗證機制與使用者、`AuthenticationResponse`（base64 解碼後的 SASL 回應，例如 XOAUTH2 的 `user=…^Aauth=Bearer …^A^A`；LOGIN 的帳號與密碼以 NUL 連接），以及結果（接受、拒絕、回覆前斷線）。
- `RejectAt(stage, code, text)`：在 `Greeting`（421、554 歡迎訊息）、`Ehlo`（EHLO 與 HELO）、`Auth`、`MailFrom`、`RcptTo`（所有收件者）、`Data`、`EndOfData`（內容收齊後，例如 554、452）拒絕。`RejectRecipient` 只拒絕指定收件者。
- `DropAt(stage)`：在該節點的回覆送出之前斷線；`Greeting` 表示連線後不送歡迎訊息就關閉，`EndOfData` 表示內容完整收到但不送最終回覆。`DropInBody(n)`：收到至少 n 個位元組的內容（尚未結尾）時斷線。
- `DelayReply(stage, t)`：該節點的回覆延遲 t 才送出。
- 設定對之後的每一條連線都有效，請在用戶端連線前設定好；要不同的行為就啟動另一台伺服器。

MailKit 5 的行為：個別收件者被拒時，預設的 `SendAsync` 擲出 `SmtpCommandException`（`ErrorCode` 為 `RecipientNotAccepted`）；改用覆寫 `OnRecipientNotAccepted` 的 `SmtpSendRequest` 子類別時，郵件寄給其餘收件者，被拒的收件者列在 `SendResult.RejectedRecipients`。MailKit 5 的完整實測行為與寫法見 [MailKit 5 使用指南](mailkit5-usage.md)。

## 重播腳本

腳本是純文字，一行對應一行協定資料：

| 前綴 | 意義 |
|------|------|
| `S: 文字` | 伺服器送出這一行（自動加上 CRLF） |
| `C: 樣式` | 用戶端必須送出符合樣式的一行 |
| `S\| 文字` | 伺服器 literal 的內容，緊接在以 `{N}` 結尾的 `S:` 行之後；多行以 CRLF 連接，內容要以 CRLF 結尾時在最後加一行空的 `S\|`；N 必須等於內容的位元組數 |
| `C\| 樣式` | 用戶端 literal 的內容樣式，多行以 CRLF 連接後整體比對 |
| `#` 開頭或空行 | 註解 |

樣式中的 `<tag>` 比對任何 tag 並記住它，`S:` 行中的 `<tag>` 換成最近一次記住的 tag；`<any>` 比對任意文字（可以是空的）。其餘文字逐字比對，大小寫有別。用戶端使用同步 literal 時，腳本要在 `C:` 行與 `C|` 內容之間寫出伺服器的 `S: + 文字`。

```text
S: * OK [CAPABILITY IMAP4rev1 LITERAL+] Scripted server ready
C: <tag> LOGIN alice@example.com <any>
S: <tag> OK Logged in
C: <tag> SELECT INBOX
S: * 1 EXISTS
S: <tag> OK [READ-WRITE] Selected
C: <tag> UID FETCH 1 (BODY.PEEK[])
S: * 1 FETCH (UID 1 BODY[] {7}
S| Hello
S|
S: )
S: <tag> OK Fetched
```

```csharp
await using ScriptedImapServer server = ScriptedImapServer.Start(ImapScript.Load(path));
using var client = new ImapClient();
await client.ConnectAsync(server.Host, server.Port, SecureSocketOptions.None, _cancellationToken);
// ……用戶端操作……
await server.Completion;   // 用戶端的行為與腳本不一致時擲出 ImapScriptMismatchException
```

- 不一致時，伺服器回給用戶端一個帶有說明的 `BAD`（無法判斷 tag 時改送 `BYE`）後斷線；例外訊息包含腳本行號、預期與實際內容。
- 若用戶端先擲出例外、測試沒有讀取 `Completion`，釋放伺服器時會改擲出不一致的例外，讓真正原因出現在測試結果中。
- 範例腳本 [`gmail-like-session.txt`](../../tests/MailDesk.Integration.Tests/Replay/Scripts/gmail-like-session.txt) 是 Gmail 風格的對話（X-GM-EXT-1、`\All`／`\Trash`／`\Junk`、X-GM-MSGID、X-GM-THRID、X-GM-LABELS），其中也記錄了 MailKit 5 登入後實際送出的查詢順序。撰寫新腳本時，可以先在預期之外的地方放一行 `C: <tag> PROBE`，從不一致訊息看出用戶端實際送出的命令。

### 錄製真實對話

```csharp
await using (FaultProxy proxy = FaultProxy.Start(fixture.Server.Host, fixture.Server.Port, ProxyProtocol.Imap))
{
    // ……透過代理執行一段操作……
    string script = proxy.Transcript.ToImapScript(connectionId: 1);
    File.WriteAllText(path, script);
}
```

匯出時用戶端的 tag 換成 `<tag>`，遮蔽的密碼與驗證資料換成 `<any>`，literal 以實際內容寫出。錄製後可以手動把不重要的參數改成 `<any>`，或改寫伺服器回應來模擬特例。

## 資料準備

```csharp
// 同一個種子與同樣的設定，每次產生的 MIME 內容逐位元組相同
TestMessage message = new TestMessageBuilder(seed: 42)
    .InTraditionalChinese()
    .WithHtmlBody("<p>內容</p>")
    .WithAttachment("報告.bin", 50_000)
    .WithMessageId("reply-42@example.com")
    .WithInReplyTo("original-41@example.com")
    .WithReferences("root-1@example.com", "original-41@example.com")
    .WithFlags(MessageFlags.Seen)
    .Build();

await using ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken);
IReadOnlyList<UniqueId> uids = await seeder.AppendAsync("INBOX", count: 500, firstSeed: 1, _cancellationToken);
await seeder.CreateFolderAsync("Clients/North", _cancellationToken);
IReadOnlyList<UniqueId> moved = await seeder.MoveAsync("INBOX", [uids[0]], "Archive", _cancellationToken);
await seeder.ExpungeAsync("INBOX", [uids[1]], _cancellationToken);
UidValidityChange change = await seeder.ForceUidValidityChangeAsync("Archive", _cancellationToken);
FolderState state = await seeder.GetFolderStateAsync("Archive", _cancellationToken);
```

- 未指定的主旨、人名、日期與內文由種子決定，內容都是虛構的，地址只用 `example.com`、`example.org`、`example.net`。
- `ImapSeeder` 直接連到伺服器（不經過代理），用來模擬「另一個郵件用戶端做了某些事」，以及在故障注入之後確認伺服器的實際狀態。附加以 MULTIAPPEND 每批 100 封進行，回傳伺服器指派的 UID。
- `ExpungeAsync` 標記刪除後以 `UID EXPUNGE` 只清除指定的郵件。
- `ForceUidValidityChangeAsync` 刪除並重建資料夾，原有郵件連同旗標與 INTERNALDATE 重新附加，回傳新舊 UIDVALIDITY 與新的 UID。

## 限制

- **沒有 TLS。** Dovecot 容器、代理與 SMTP 伺服器都只有純文字連線，不支援 STARTTLS、IMAPS、SMTPS；TLS 握手與憑證驗證必須另外以真實帳號驗證。也不要在經過代理的連線上啟用 `COMPRESS=DEFLATE`，壓縮後的資料代理無法解讀。
- **代理**假設用戶端一次只有一個 IMAP 命令在途（MailKit 的行為）：回覆動作從命令轉送後伺服器送來的第一行開始作用，不支援 IMAP pipelining 下精確的回覆歸屬。能力隱藏只支援 IMAP。literal 與郵件內容完整保存在記憶體中以便匯出，大量資料的測試會占用相應的記憶體。
- **重播伺服器**只服務一條連線，嚴格依腳本順序進行，不會自動回應腳本以外的命令；等待用戶端送出下一行的上限是 10 秒；`<tag>` 與 `<any>` 沒有跳脫寫法；literal 內容必須是 UTF-8 文字且只能以 CRLF 換行（匯出不符合的 literal 會擲出 `NotSupportedException`）；行尾空白也會參與比對。
- **SMTP 伺服器**不檢查帳號密碼，不支援 STARTTLS、CHUNKING（BDAT）、SMTPUTF8 與 DSN，`SIZE` 只宣告不檢查；故障設定沒有「只發生一次」的選項。
- **資料準備**：IMAP 不允許刪除 INBOX，所以 INBOX 無法強制改變 UIDVALIDITY；重新附加時不保留自訂關鍵字。
