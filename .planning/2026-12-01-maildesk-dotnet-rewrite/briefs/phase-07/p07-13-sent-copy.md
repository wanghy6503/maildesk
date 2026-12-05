# P07-13 寄件副本、核對與送出後的處理

- **Effort**：high　**依賴**：P07-11（提交狀態機）、P07-05b（同步執行者的寄出類工作掛點）、P06-04，都已整合（API 見 `w2-api.md`）
- **先讀**：`common.md`、`w2-api.md`（P07-11、P07-05b 段落）、規格 8.5 第 5 點（核對）、8.6（全部）、8.10（送出後的處理）、6.2 ～ 6.5、6.9 ～ 6.10（操作日誌、策略、執行與核對）；`docs/notes/mailkit5-usage.md` 第 4.5、4.7、9.4 節。
- **擁有的移轉指令稿**：`0007_sending.sql` 中寄件副本的欄位（與 P07-11 共用；只做你需要的增加）。

## 目標

提交成功之後的一切，都在帳號的同步執行者中以 P07-05b 的寄出類工作掛點執行：寄件副本狀態機（核對、附加、結果不明的核對、晚到重複副本的清除、失敗與重試）、結果待確認的寄送的核對（使用者在待寄匣按「核對」）、送出後的處理（來源郵件的已回覆或已轉寄、寄送並封存）。

## 範圍（獨佔）

- `src/MailDesk.Infrastructure/Sending/SentCopy/**`（新建）：寄件副本與核對的寄出類工作、寫入。
- `src/MailDesk.Infrastructure/Sending/PostSend/**`（新建）：送出後的處理。
- **允許修改的既有程式**（只做需要的部分，每一處在回報中列出）：`src/MailDesk.Core/Sending/**` 與 `src/MailDesk.Infrastructure/Sending/*.cs`（P07-11：加入「重試副本」與「核對」的命令與寄件副本的轉換）、`src/MailDesk.Core/Operations/**`（`MailActionPlanner` 加入標記已回覆與已轉寄的動作，作用在單一郵件的副本；寄送並封存使用既有的封存動作與「沒有資料夾的檢視」）、`Storage/Operations/**`（旗標位元已在 `OperationSql`）、`Sync/AccountSyncActor.Operations.cs` 與 `Protocols/Imap/ImapSession.Write.cs`（`$Forwarded` 關鍵字的 `UID STORE`；目前 `Forwarded` 會以不支援失敗）、`Mime` 或 `Sync` 中把伺服器的 `\Answered` 與 `$Forwarded` 寫入副本旗標的對應（確認同步已讀入，沒有時補上）。
- 測試：`tests/MailDesk.Infrastructure.Tests/Sending/SentCopy/**`、`.../PostSend/**`、`tests/MailDesk.Core.Tests/Operations/**`（新動作的策略表）、`tests/MailDesk.Integration.Tests/Sending/SentCopy/**`（Dovecot、故障注入、IMAP 重播）。

## 內容

1. **寄件副本**（規格 8.6）：政策（Gmail 伺服器保存、不附加；其他核對後附加）；等待 30 秒、帳號已連線才開始；核對以 `UID SEARCH HEADER Message-ID` 加 ENVELOPE 完全比對；附加前先寫入附加中，APPEND 快照位元組（旗標已讀），以 APPENDUID 記下；結果不明時重新連線後核對（找到 → 完成；沒有 → 再附加：附加副本不會再次寄出郵件）；10 分鐘內同步看到另一份同 Message-ID 的郵件時刪除自己附加的（`UID STORE +FLAGS.SILENT (\Deleted)` 加 `UID EXPUNGE`，沒有 UIDPLUS 時保留重複）；沒有寄件備份資料夾、資料夾不存在、沒有權限、空間不足的失敗與 1、5、15 分鐘的重試，第 3 次後失敗；「重試副本」回到等待。**寄件副本的任何狀態都不改變提交的狀態**。
2. **核對**（規格 8.5 第 5 點）：結果待確認的寄送由使用者要求核對時，在寄件備份資料夾（使用標籤的帳號為所有郵件）以同樣的方式尋找；找到 → `CompleteWithFoundCopy`（提交已接受、寄件副本完成）；找不到 → 維持結果待確認並記下「寄件備份中找不到」（讀取模型可以顯示）。核對不會重新寄送。
3. **送出後的處理**（規格 8.10 第 2、3 點）：讀出送出後待處理的寄送（`ReadPostSendWork`），對來源郵件建立來源為自動、不加入復原堆疊的批次：回覆與全部回覆設定已回覆、轉寄與以附件轉寄設定已轉寄；寄送並封存時封存來源的討論串；完成後 `CompletePostSend`。來源郵件已被清除時直接完成。這些批次經 `IMailOperations` 的既有路徑（策略加列、表格化測試）。
4. 日誌不記錄位址與主旨。

## 驗收條件

- **M11**（Integration）：伺服器接受郵件後，寄件副本的 APPEND 回覆遺失（故障注入）、APPEND 明確失敗、在附加中強制終止子程序——每一種情形都不重送郵件（SMTP 伺服器只收到一封），寄件副本最後恰好一份（或失敗並可重試副本）。
- **M12**（重播）：Gmail 的寄送不送出任何 APPEND，寄件副本狀態是不需要。
- 核對已經自動保存的伺服器（模擬 Microsoft：寄出後伺服器自己放一份）不附加第二份；10 分鐘內晚到的重複副本被清除（只刪自己附加的那一份）。
- 結果待確認的核對：找到時已接受且寄件副本完成；找不到時維持並帶說明。
- 送出後的處理：來源郵件在伺服器上有 `\Answered` 或 `$Forwarded`（Dovecot 查證）；寄送並封存把來源討論串移出收件匣；策略表的新列有表格化測試；`Forwarded` 的 STORE 送出關鍵字。
- 同步、操作的既有測試照樣通過；`Build,Format`、架構測試通過。

## 禁止事項

- 寄件副本與核對的任何路徑都不得再次提交；不送一般 EXPUNGE；不刪除不是自己附加的郵件（晚到的重複副本只刪自己的）。
