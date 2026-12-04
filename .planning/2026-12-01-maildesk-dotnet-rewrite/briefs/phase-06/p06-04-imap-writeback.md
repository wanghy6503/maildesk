# P06-04 IMAP 回寫執行（建議 Effort：xhigh）

先讀 `briefs/phase-06/common.md`（共同規則與 Wave 2 的分工）與 `briefs/phase-06/w2-wave1-api.md`（Wave 1 的公開 API，特別是 P06-02 的狀態轉換與讀取），再讀本說明。

## 目標

實作規格 6.9、6.10、6.11 第 1 點與 6.12 第 2 ～ 4 點：同步執行者把操作日誌當成使用者請求的工作來源，在命令連線上送出寫入類命令，經 P06-02 的狀態轉換 API 在一個交易中寫入結果、繫結與核對。不改同步的規劃規則；繫結沿用既有的新郵件步驟。

## 範圍（只修改這些）

- `src/MailDesk.Infrastructure/Protocols/Imap/`：寫入類命令（建議新檔 `ImapSession.Write.cs`：SELECT、`UID STORE` 加減旗標與 X-GM-LABELS、`UID MOVE`、`UID COPY`、`UID EXPUNGE <uids>`、只供清空資料夾的一般 `EXPUNGE`、核對用的 `UID SEARCH UID <uids>`）、`ImapOperation` 的新成員、`ImapErrorClassifier` 對寫入命令的回應碼（`[TRYCREATE]`、`[NONEXISTENT]`、`[NOPERM]`、`[OVERQUOTA]`、SELECT 回應唯讀）、`UidSets` 依 8,000 位元組分段。
- `src/MailDesk.Core/Sync/SyncContracts.cs` 的 `ServerCapabilities`：加入 `Move`、`UidPlus`（本 Wave 只有你修改這個檔），`ImapConnector` 依伺服器宣告填入。
- `src/MailDesk.Infrastructure/Sync/`：執行者的工作來源與步驟（建議新檔 `AccountSyncActor.Operations.cs`）、操作的執行與核對（例如 `OperationRunner`）、喚醒機制、`MailSyncServiceCollectionExtensions` 的必要註冊。既有檔案只做接上工作來源所需的修改。
- 測試：`tests/MailDesk.Infrastructure.Tests` 的 `Protocols/`、`Sync/` 新檔案；`tests/MailDesk.Integration.Tests/Operations/`（新）；`Sync/SyncHarness` 可以加入允許寫入的組成與「整個過程沒有一般 EXPUNGE」的斷言（`AssertOnlyReadCommands` 保留給只同步的測試，既有測試不改）。

## 要點

1. **工作來源**（6.9 第 1 ～ 3 點）：每個步驟結束後先執行可以執行的操作，再繼續同步；可以執行的條件由 P06-02 的查詢決定（不要自己重寫）。帳號不是連線中、同步中或已同步時不執行；恢復連線後第一個步驟就是送出日誌中的操作。操作寫入日誌時要喚醒該帳號的執行者：訂閱 `IChangeSetFeed`（來源是本機操作的變更集）或 P06-02 提供的通知，二擇一並在回報中說明。
2. **開啟資料夾**（6.9 第 4 點）：執行操作以 SELECT 開啟，之後的同步步驟照常以 EXAMINE 開啟；執行者記錄的「已開啟資料夾與世代」要區分唯讀與讀寫。SELECT 回應唯讀時操作失敗（沒有權限）。
3. **前置條件**（6.10 第 1 點）：UIDVALIDITY 不等於操作的世代時不送出任何命令，操作失敗；目標副本在已確認狀態中已不存在時略過該目標。
4. **命令**（6.10 第 2 ～ 4、7、8 點）：只加減一個旗標，不用 `UNCHANGEDSINCE`；不採用 COPYUID；MOVE 或 COPY 之前以 STATUS 取得目的地的 UIDNEXT，**先**經 P06-02 改為送出中並寫入核對資料，**然後**才送出（6.12 第 2 點）。沒有 MOVE 而有 UIDPLUS 時每一步完成後記錄複製進度，重新開始時從下一步繼續。兩者皆無時搬移失敗；沒有 UIDPLUS 時永久刪除失敗。清空資料夾以操作記錄的上界為範圍，沒有 UIDPLUS 時才送一般 `EXPUNGE`。
5. **MailKit 的限制**：MailKit 的 `MoveToAsync` 在沒有 MOVE、`ExpungeAsync(uids)` 在沒有 UIDPLUS 時都會自行退回一般 EXPUNGE（可能永久清除其他用戶端剛標記刪除的郵件）。這兩個 API 只在對應能力存在時呼叫；`CopyToAsync` 沒有 UIDPLUS 時會改用序號 COPY，也不要在那種情況呼叫。退回路徑自己組成。細節見 `docs/notes/mailkit5-usage.md` 的搬移與清除兩節。
6. **繫結**（6.10 第 5 點）：搬移在伺服器完成 → P06-02 的 `MoveLeftSource`（改為等待目的地；來源的已確認副本保留到繫結才移除）→ 立即對目的資料夾做一次新郵件步驟 → 目的資料夾的已同步範圍涵蓋記錄的 UIDNEXT 之後，以每封目標郵件在目的地 UID 不小於記錄值的副本繫結。目的資料夾的步驟失敗時，等它下一次成功的新郵件步驟。不使用標籤的帳號與 Gmail（所有郵件、垃圾郵件、垃圾桶之間）都適用。
7. **核對**（6.10 第 6 點）：命令送出後連線中斷、逾時或回覆遺失，以及重新啟動時發現送出中的操作，依操作種類核對再決定；MailKit 對「送出前斷線」與「已生效但回覆遺失」擲出相同的例外，一律視為結果不明。核對時世代已改變則失敗。
8. **失敗**（6.11 第 1 點的表）：網路、驗證、暫時無法服務不計入操作的失敗，交給帳號狀態；伺服器錯誤依退避重試 3 次、協定錯誤換新連線重試 1 次後失敗；資料夾不存在時失敗並排定列出資料夾。重試時間與嘗試次數經 P06-02 的 API 記錄。
9. **Gmail**：標籤在所有郵件上以 `UID STORE ±X-GM-LABELS`，收件匣標籤是 `\Inbox`、其他以路徑表示（沿用 `GmailLabel` 的對應）；不開啟標籤的信箱；所有郵件上不標記刪除、不清除。
10. **日誌**（6.10 第 9 點）：種類、帳號代碼、資料夾識別碼、目標數、結果、錯誤的類別與原因、耗時；不記錄位址與主旨。

## 驗收條件

1. **M01**：以 Dovecot 建立「操作建立之後，其他用戶端清除了序號較小的郵件」的情境，操作仍作用在正確的 UID（逐字稿只有 `UID` 開頭的命令指稱郵件）。
2. **M02**：資料夾在伺服器上被刪除重建（UIDVALIDITY 改變）後，舊世代的等待中操作失敗、不送出任何命令；送出中的在核對時失敗。
3. **M09**：以 `FaultProxy` 在 `UID MOVE` 送出後切斷或吞掉回覆，核對後不重複複製；以 `HideCapabilities("MOVE")` 在 COPY 完成後中斷，重新開始時只做標記刪除與 `UID EXPUNGE`，目的地只有一份；兩邊都找不到的目標略過。
4. **M07**：離線時「設為已讀」，期間其他用戶端加上星號並去掉已讀；恢復連線後伺服器上是已讀＋星號，本機的已確認狀態相同。
5. **M05**：操作只在命令連線上送出；IDLE 連線的逐字稿沒有任何寫入類命令，執行操作期間 IDLE 不中斷。
6. **沒有一般 EXPUNGE**：Operations 整合測試的每個測試結束時斷言所有連線的逐字稿沒有一般 `EXPUNGE`；唯一的例外是「沒有 UIDPLUS 的清空資料夾」測試，它斷言恰好一次。
7. 每種操作對 Dovecot 端對端：設定旗標、搬移（MOVE 與 COPY 兩條路徑）、永久刪除、清空資料夾（建立之後才到達、UID 大於上界的郵件不受影響）；沒有 MOVE 也沒有 UIDPLUS 時搬移與永久刪除以對應的原因失敗、伺服器沒有改變。Gmail 的標籤命令以重播伺服器（`ScriptedImapServer`）驗證逐字的命令。
8. **重新啟動**：同一個資料庫上重建執行者時，送出中的操作先核對再繼續；等待目的地的在下一次成功的新郵件步驟繫結；啟動時沒有刪除任何未結束的操作。
9. 6.11 第 1 點的每一列至少一個測試（單元測試以假的連線或重播伺服器即可）。
10. `Build,Format`、架構測試、Infrastructure 的 `Protocols`、`Sync` 命名空間、Integration 的 `Sync`、`Operations` 全部通過。

## 注意

- 本 Wave 同時有 P06-05（復原）與 P06-06（操作介面）在 Presentation 與 Core 作業；你不碰介面，也不改 P06-02 的儲存程式碼。需要 P06-02 的 API 沒有的能力時，在回報中提出，必要時在你的範圍內以讀取查詢補足並說明。
- 資料夾的建立、更名、刪除（6.14）不在本項，由 Wave 3 的 P06-07 實作。
- 整合測試需要 Docker 上的 Dovecot；測試程序已處理使用者家目錄中 Java 版 Testcontainers 設定檔的相容問題，不要修改那個檔案。
