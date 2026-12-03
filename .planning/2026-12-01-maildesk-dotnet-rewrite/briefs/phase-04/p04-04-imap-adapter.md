# P04-04 IMAP 配接器與連線建立（Effort：xhigh）

## 目標

以 MailKit 5 實作同步與下載使用的 IMAP 配接器，以及 IMAP 與 SMTP 的連線建立（TLS 驗證與放行憑證、以 `IMailCredentialSource` 驗證、伺服器特例）。配接器只負責「送出命令、把回應轉成 MailKit 以外的型別、把失敗轉成 `MailError`」：它不寫入資料庫、不決定同步的步驟、不做重試與退避（那些在 Wave 2 的同步執行者 P04-06）。登入檢查的編排在 P04-10，它會用你的連線建立。

## 你獨佔的範圍

- `src/MailDesk.Infrastructure/Protocols/`（新資料夾，命名空間 `MailDesk.Infrastructure.Protocols`，可再分 `Imap`、`Smtp` 等子資料夾）
- `tests/MailDesk.Infrastructure.Tests/Protocols/`（不需要伺服器的單元測試）
- `tests/MailDesk.Integration.Tests/Protocols/`（Dovecot 與重播伺服器的測試）；重播腳本放在 `tests/MailDesk.Integration.Tests/Replay/Scripts/`（只新增檔案，檔名以 `protocols-` 開頭；這個資料夾的 `.txt` 會複製到輸出目錄），或以原始字串寫在測試中。
- `tests/MailDesk.ProtocolTesting/` 中的**新檔案**：例如以自簽憑證終止 TLS、再轉送到 Dovecot 或重播伺服器的測試伺服器。既有的檔案不修改；需要改既有的代理或重播伺服器時在回報中提出。

## 規格與參考

- `docs/SPEC.md`：4.1（原則，特別是第 3、4、7 點）、4.3 第 4、5 點（EHLO 名稱、登入檢查會怎麼用你的連線）、4.4（TLS 與憑證，全部）、4.7 第 2 ～ 4 點（三條連線、建立連線、IDLE）、4.8 第 1、2、5、7 點（錯誤分類、例外對應、閒置連線、日誌與協定紀錄）、4.9（資料夾與角色）、4.10（Gmail 模型）、4.12（你要提供的命令，見下方第 6 點）、4.14 第 5 點（分段下載）、4.16（伺服器特例，全部）。
- `docs/notes/mailkit5-usage.md`：第 0 節、第 2、3、5、6.1、8、9 節是你的主要依據；第 8 節的失敗對照表就是例外轉成 `MailError` 的來源。`tests/MailDesk.Integration.Tests/MailKit/` 的 170 個測試是 MailKit 行為的實證，可以參考寫法。
- `docs/notes/protocol-testing.md`：Dovecot 容器（沒有 TLS、只有 PLAIN 與 LOGIN 驗證）、故障注入代理（斷線、停滯、隱藏能力、逐字稿）、重播伺服器、資料準備工具。
- Legacy 的對照：`.planning/2026-12-01-maildesk-dotnet-rewrite/research/legacy-02-sync-engine.md` 第 3.1、3.4、6 節與第 10c 節（以 MailKit 重寫時要處理的差異）。

## 設計要求

1. **連線建立**（4.7 第 3 點、4.4）：連線逾時 30 秒；命令逾時是 60 秒沒有資料往來。加密方式對應 `SecureSocketOptions`：連線即加密、STARTTLS（伺服器不支援就失敗，不退回明文）、不加密。憑證以作業系統驗證；失敗時只有伺服器設定的放行憑證等於 leaf 憑證以 DER 編碼的 SHA-256（64 個小寫十六進位字元、精確相等）才接受，否則以 `CertificateUntrusted` 失敗並附上 `ServerCertificateInfo`（主體、簽發者、有效期間、指紋、`CertificateProblems`）。驗證：密碼，或 XOAUTH2 加 access token（不使用 OAUTHBEARER）；伺服器拒絕時呼叫 `IMailCredentialSource.Reject` 交回被拒的憑證，再以 `CredentialRejected` 失敗（重試由執行者決定）。之後依特例送出 ID（只有 Coremail）、有 QRESYNC 時 `ENABLE QRESYNC`（iCloud 例外），產生 `ServerCapabilities`（Core 契約）。
2. **SMTP**：只做到登入為止（4.3 第 5 點）：連線、TLS 驗證（與 IMAP 相同的放行規則）、EHLO 名稱固定為 `[127.0.0.1]`、驗證（密碼或 XOAUTH2）。提供「建立已驗證的連線」與「結束連線」，不提供任何寄送的方法（寄送在 Phase 8，會沿用這個連線建立）。
3. **例外的對應**（4.8 第 1、2 點）：依例外的型別、IMAP 回應碼（`[UNAVAILABLE]`、`[INUSE]`、`[LIMIT]`、`[SERVERBUG]`、`[NONEXISTENT]`、`[AUTHENTICATIONFAILED]` 等）與 NO、BAD、BYE 分類，不解析訊息文字；同時判斷連線是否還能用（指南第 5.1 節），不能用時配接器把自己標為已中斷，呼叫端要建立新的連線。只能從訊息文字分辨的情形（例如某些供應者以 `[ALERT]` 加文字表示需要應用程式密碼）不要解析文字，歸入最接近的通用原因，並在回報中列出，留給 P04-11 以真實帳號確認。對應以表格化測試固定。
4. **資料夾**（4.9、4.10）：以 LIST 列出個人命名空間的所有資料夾（不只訂閱的），伺服器有 LIST-STATUS 時一併取得狀態；略過 `\NoSelect`、`\NonExistent`；重複的路徑合併、屬性取聯集；判定角色（`INBOX`、SPECIAL-USE、多語系名稱表，名稱表以表格化測試固定）；不使用標籤的帳號標出不同步的虛擬 `\All`、`\Flagged`；使用標籤的帳號（`X-GM-EXT-1`）分出三個要同步的資料夾與其他的標籤（4.10 第 2 點）。X-GM-LABELS 的值轉成「系統標籤（收件匣、寄件備份、草稿、重要）、略過的值（星號、垃圾桶、垃圾郵件）或標籤路徑」（4.10 第 3 點）；把名稱對應到資料庫中的集合是執行者的事。
5. **資料夾狀態**：開啟資料夾一律以 EXAMINE（唯讀），回傳 `FolderServerState`；命令連線上已有選取中的資料夾時，開啟下一個之前先送 NOOP（Dovecot 的特例）。HIGHESTMODSEQ 為 0 時以 `null` 回報。UIDNEXT 不是正數或沒有回報時（Coremail 等），以最大的 UID 加一代替並標為估計值：有 ESEARCH 時 `UID SEARCH RETURN (MAX) ALL`，沒有時取得最後一封的 UID。也提供以 STATUS 取得多個資料夾狀態的方法。
6. **同步的命令**（4.12）：同步規劃器（P04-05，平行開發）的步驟會一對一地對應到下列操作，請提供：
   - 旗標摘要：`UID FETCH <範圍> (<旗標摘要>)`，可選 `CHANGEDSINCE <MODSEQ>` 與 `VANISHED`（只在 QRESYNC 已啟用時）。
   - 完整摘要：4.12 第 9 點的項目（有 CONDSTORE 時加 MODSEQ；伺服器宣告 PREVIEW 時才要求預覽文字，否則 MailKit 會自行下載文字部分；使用標籤的帳號加 X-GM-MSGID、X-GM-THRID、X-GM-LABELS；`References`、`List-Unsubscribe`、`List-Unsubscribe-Post` 標頭）。
   - 範圍內存在的 UID：`UID SEARCH UID <範圍>`；範圍內的數量：`UID SEARCH RETURN (COUNT) UID <範圍>`（需要 ESEARCH）。
   - 指定的一組 UID（例如核對時補上缺少的副本）也要能抓取完整摘要與旗標摘要。
   - 範圍大小（1,024、10,000、`MESSAGELIMIT`）由規劃器決定；配接器在單一範圍超過 `MESSAGELIMIT` 時以 `ArgumentException` 拒絕（呼叫端的錯誤）。UID 集合由配接器壓縮成區間，必要時拆成多個命令，讓每個命令不超過 8,000 位元組（4.16）。所有範圍寫出明確的上下界，不使用 `*`。
   - 回傳的資料型別不暴露 MailKit 的型別（`IMessageSummary`、`UniqueId` 等），讓執行者與之後的 MIME 建模（P04-07）不必依賴 MailKit 的細節；但 BODYSTRUCTURE 與 ENVELOPE 的內容要完整保留（P04-07 依 BODYSTRUCTURE 判定部分的角色，你不必做這個判定）。
7. **不完整的回應**（4.12 第 7 點）：回應帶有 `[MESSAGELIMIT]`、抓取途中斷線、或任何無法確定回應涵蓋整個範圍的情形，結果要標為不完整，呼叫端不得據以推論刪除；斷線前已收到的摘要（MailKit 只在事件中提供）也要交給呼叫端，連同造成中斷的 `MailError`。設計讓呼叫端不可能忽略「不完整」。
8. **未經請求的回應**：連線上的 EXPUNGE（UID 由已知的序號對應）、VANISHED、FETCH（旗標變更）在事件處理常式中只記錄資料、不下命令，由呼叫端在每個命令之後取出（4.7 第 2 點）。
9. **按部分下載**（4.14 第 5 點）：以 `BODY.PEEK[<部分>]<位移.長度>` 每段 1 MB 寫入呼叫端提供的串流，回報進度、可以取消；完整原始內容是 `BODY.PEEK[]` 的分段。下載的是伺服器傳回的原始位元組（尚未解除傳輸編碼），解碼不在你的範圍。郵件已不存在時以 `MessageMissing` 失敗。
10. **IDLE**（4.7 第 4 點、指南第 3.9、9 節）：以 `IdleAsync` 加兩個期限包裝：9 分鐘時送出 DONE 再重新進入 IDLE；DONE 之後 60 秒內沒有完成就中斷連線並以網路類錯誤結束。通知（EXISTS、EXPUNGE、FETCH、VANISHED）以事件或回呼交給呼叫端；去抖動與快速同步由執行者處理。期限要能在測試中縮短（以選項或 `TimeProvider`）。伺服器沒有 IDLE 時，呼叫端改為輪詢，配接器不必模擬。
11. **協定紀錄**（4.8 第 7 點）：預設關閉；開啟時寫到呼叫端指定的檔案，驗證的內容遮罩（MailKit 的 `IAuthenticationSecretDetector`），每段連續的資料只記錄前 4 KB。命令列診斷（P04-10）以 `--protocol-log` 開啟它。
12. **特例**（4.16）：判定與處理都集中在一處，可以用表格測試判定（例如收信主機、歡迎訊息、能力），再以重播腳本測試處理。判定用到收信主機的特例（iCloud、Yahoo）在測試中連到 `127.0.0.1`，所以判定的輸入要能與實際連線的位址分開提供。Yahoo 的 COPYUID 特例屬於第 6 章，這裡只要能判定。
13. **只讀取**（4.1 第 3 點）：配接器的公開 API 中沒有任何會改變伺服器的操作。日誌依 4.8 第 7 點，不記錄位址、主旨、內文、權杖與密碼。
14. 提供 `IServiceCollection` 的擴充方法註冊你的元件（Main 在整合時接到桌面程式）。

## 驗收條件

- **Dovecot 整合測試**（透過故障注入代理）：連線、密碼驗證與錯誤密碼、能力（含隱藏 QRESYNC、CONDSTORE、ESEARCH、IDLE 後的值）、列出資料夾與角色、開啟資料夾的狀態、旗標摘要（含 CHANGEDSINCE 與 VANISHED）、完整摘要、存在的 UID 與數量、分段下載（含取消與進度）、未經請求的 EXPUNGE 與 VANISHED、IDLE 收到其他連線造成的新信、IDLE 的兩個期限（以代理讓 DONE 停滯，確認在縮短後的期限內中斷）、抓取途中斷線時取得已收到的摘要並標為不完整。
- **TLS**：以自簽憑證的 TLS 測試伺服器驗證：沒有放行時以 `CertificateUntrusted` 失敗並附上正確的指紋與問題；放行正確的指紋時連線成功；放行其他指紋時失敗；STARTTLS 不被支援時失敗而不退回明文。SMTP 同樣以這個伺服器驗證一次。
- **SMTP**：對 `ScriptedSmtpServer` 連線、EHLO 名稱是 `[127.0.0.1]`、驗證後結束；伺服器沒有收到 MAIL、RCPT、DATA。
- **XOAUTH2、Gmail 與特例的重播測試**：XOAUTH2 驗證與被拒時呼叫 `Reject`；Gmail 的資料夾與標籤分類、X-GM-MSGID、X-GM-THRID、X-GM-LABELS 的解讀；4.16 表中每一列可以在配接器層驗證的特例（iCloud 不啟用 QRESYNC、Dovecot 的 NOOP、HIGHESTMODSEQ 為 0、UIDNEXT 缺少、Coremail 的 ID、`MESSAGELIMIT` 與 `[MESSAGELIMIT]`、Microsoft 的 LIST NO 與 BYE、非 Gmail 的虛擬資料夾、命令長度）。
- **只送唯讀命令**：在 Dovecot 上透過代理執行配接器的每一個公開操作，以逐字稿斷言用戶端送出的命令只有讀取類（例如 CAPABILITY、驗證、ID、ENABLE、NAMESPACE、LIST、STATUS、EXAMINE、NOOP、IDLE／DONE、UID FETCH、UID SEARCH、LOGOUT），沒有 SELECT、STORE、EXPUNGE、COPY、MOVE、APPEND、CREATE、DELETE、RENAME、SUBSCRIBE，抓取內容一律是 `BODY.PEEK`。
- 例外對應、角色名稱表、X-GM-LABELS 分類、特例判定、UID 集合壓縮的表格化單元測試。
- `pwsh scripts/check.ps1 -Check Build,Format` 通過；`dotnet test --project tests/MailDesk.Integration.Tests -- --filter-class "*<你的類別>"` 與你的單元測試全部通過。Docker 無法使用時明確回報，不以略過代替。

## 禁止

- 不寫入資料庫、不實作同步規劃、執行迴圈、重試與退避、帳號狀態（P04-05、P04-06）。
- 不實作 OAuth 的流程與權杖管理（P04-03）；測試以 `IMailCredentialSource` 的替身提供密碼與假的 access token。
- 不判定 MIME 部分的角色、不解碼內容（P04-07）。
- 不實作任何寫入伺服器的操作（第 6 ～ 8 章）。
