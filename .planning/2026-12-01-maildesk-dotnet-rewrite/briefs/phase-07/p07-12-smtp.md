# P07-12 SMTP 傳輸與寄送工作者

- **Effort**：high　**依賴**：P07-11（已整合，API 見 `w2-api.md`）、P01-05（協定測試基礎設施）
- **先讀**：`common.md`、`w2-api.md` 的 P07-11 段落、規格 8.5 第 2 ～ 4 點、8.11、8.12、4.7 ～ 4.8（帳號狀態與錯誤分類）；ADR-0006 第 21 ～ 23 點；`docs/notes/mailkit5-usage.md` 第 6 節（全部）、第 8 節、第 9.4 節；`docs/notes/protocol-testing.md`（行程內 SMTP 伺服器與故障注入代理的用法）；既有的 `src/MailDesk.Infrastructure/Protocols/Smtp/`（Phase 4 的連線與登入檢查）。

## 目標

把一筆待送出的寄送真的交給 SMTP 伺服器：連線與驗證、大小檢查、全有或全無的收件者、傳送進度、依規格 8.12 分類結果，以及在背景依帳號逐筆提交的寄送工作者（包含啟動時的當機復原與關閉時的等待）。

## 範圍（獨佔）

- `src/MailDesk.Infrastructure/Sending/Transport/**`（新建）：SMTP 傳輸、結果分類、寄送工作者（主機的背景服務）、`AddSmtpSending()` 之類的註冊。不修改 P07-11 的 `src/MailDesk.Infrastructure/Sending/*.cs`（需要時在回報中提出）。
- `src/MailDesk.Infrastructure/Protocols/Smtp/**`：可以擴充既有的連線類別讓它能寄送（不改變登入檢查的行為，Phase 4 的測試要照樣通過）。
- 測試：`tests/MailDesk.Infrastructure.Tests/Sending/Transport/**`、`tests/MailDesk.Integration.Tests/Sending/Transport/**`；需要時擴充 `tests/MailDesk.ProtocolTesting`（只新增，例如可編寫行為的 SMTP 伺服器缺少的劇本）。

## 內容

1. **傳輸**：輸入是帳號的寄件設定與憑證（沿用 Phase 4 的憑證來源：密碼或 OAuth 權杖）、快照的位元組（從內容檔案區讀出）、信封。行為依規格 8.11：`LocalDomain = "[127.0.0.1]"`；EHLO 之後比對 `MaxSize`；以明確信封與全有或全無的請求送出（MailKit 使用指南 6.3 的寫法）；以傳送進度判斷內容是否已開始傳送；期限依規格；每次一條新連線，完成後登出。快照以 `MimeMessage.Load` 解析後寄送，不修改位元組（不要共用解析出的物件）。
2. **分類**：規格 8.12 的每一列對應到 P07-11 的提交結果型別（`SubmissionAccepted`、`SubmissionRetryableFailure`、`SubmissionPermanentFailure`（含原因與被拒的收件者）、`SubmissionAuthenticationFailure`、`SubmissionOutcomeUnknown`）。狀態碼的暫時或永久以第一位數判斷（452 是暫時）；Microsoft 的 SMTP AUTH 停用（535 5.7.139）是永久的特有原因；憑證錯誤是永久。分類是可以單獨測試的純函式（輸入例外、傳送進度、SMTP 回應）。
3. **寄送工作者**：
   - 啟動時先呼叫 `SubmissionService.RecoverInterruptedAsync`，再開始處理。
   - 每個帳號一個邏輯佇列，同一帳號一次一筆、依建立順序（`ReadStartableAsync`）；不同帳號可以平行。
   - 帳號需要重新授權、停用、或網路不可用時不開始提交（看 Core 的帳號狀態介面與網路可用性；驗證失敗時寄送回到待送出、不計次，帳號狀態依 4.7 改為需要重新授權——看 Phase 4 怎麼回報驗證失敗給帳號狀態，沿用同一條路徑）。
   - 喚醒的時機：寄送的變動通知、帳號狀態改變、網路恢復、`NextAttemptAt` 到期（以注入的 `TimeProvider` 設計時器）。
   - `BeginAsync` 之後一定以 `RecordResultAsync` 寫入結果（它不接受取消）；任何非預期的例外分類為「結果不明」只在內容已開始傳送之後，否則是可以重試。
   - 關閉時：正在提交的寄送等待最多 10 秒；仍未完成時中斷連線並結束（下次啟動時成為結果待確認，因為它還在提交中）。
4. 日誌依規格 8.11 第 6 點，不記錄位址、主旨與伺服器回應中的位址（回應文字寫進寄送的錯誤欄位之前也去掉位址）。

## 驗收條件

- 分類的表格化單元測試：規格 8.12 每一列。
- **M10**（Integration，以行程內可編寫行為的 SMTP 伺服器與故障注入代理）：連線被拒、歡迎訊息 4xx／5xx、驗證被拒、MAIL FROM 4xx／5xx（含大小）、RCPT TO 部分收件者被拒（斷言沒有送 DATA、伺服器沒有郵件）、DATA 被拒、內容送完後 4xx（452）與 5xx、354 之前斷線、內容傳送中斷線、內容送完後最終回覆前斷線、最終回覆前逾時，每一種的分類與寄送的最終狀態都正確；結果不明的寄送沒有被自動重送（工作者再執行一輪、伺服器只收到一封或零封）。
- 線路上的位元組等於快照（`LocalDomain` 在 EHLO 中；沒有電腦名稱）。
- 寄送工作者的測試：同帳號依序、一次一筆；需要重新授權與網路不可用時不開始；`NextAttemptAt` 到期後重試；啟動時的復原；關閉時的等待與中斷。
- Phase 4 的 SMTP 登入檢查測試照樣通過；`Build,Format`、架構測試通過。

## 禁止事項

- 不自動重送結果不明的寄送；不在寄送前修改快照的位元組；不在日誌記錄位址或內容。
