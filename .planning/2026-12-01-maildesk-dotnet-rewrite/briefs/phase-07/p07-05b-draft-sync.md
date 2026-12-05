# P07-05（第二段）草稿與伺服器的同步

- **Effort**：max　**依賴**：P07-05a（已整合）、P07-10（MIME 組裝，已整合）、P06-04
- **先讀**：`common.md`、`w2-api.md`（P07-05a、P07-10 的段落，以及 P07-05a 留給你的資料狀態）、規格 7.7 第 4 點、7.9（全部）、4.7 ～ 4.12（同步執行者、錯誤、資料夾、Gmail 模型、檢查點、規劃）、6.9 ～ 6.12（執行者如何在步驟之間執行操作、核對、當機）；ADR-0016 第 2 ～ 5、7、12 點；`docs/notes/mailkit5-usage.md` 第 4.4 ～ 4.7、5、9.4 節；`src/MailDesk.Infrastructure/Sync/AccountSyncActor*.cs`（特別是 `IterateAsync`、`ServicePendingWorkAsync`、`RunOperationsAsync`、`RunFolderCommandsAsync` 如何掛在一輪同步的步驟之間）。
- **擁有的移轉指令稿**：`0006_drafts.sql`（與 P07-05a 共用；只做你需要的增加）。

## 目標

規格 7.9 的整個伺服器端：把本機草稿上傳到伺服器的草稿資料夾並取代上一份、偵測其他用戶端的修改與刪除、衝突副本、採用伺服器上的草稿、墓碑的伺服器副本刪除、上傳中當機或回覆遺失的核對；並在同步執行者中建立一個**通用的寄出類工作掛點**，P07-13（寄件副本）之後沿用它。

## 範圍（獨佔）

- `src/MailDesk.Infrastructure/Sync/Outbound/**`（新建）：掛點的介面與執行者端的轉接（例如 `IAccountOutboundWork`：這個帳號是否有現在可以執行的工作、執行、下一個到期時間；執行時取得的工作階段提供命令連線上的 IMAP 命令（沿用執行者的失敗語意）、依角色或識別碼找資料夾、伺服器能力、要求某個資料夾做一次新郵件步驟、重新列出資料夾）。
- `src/MailDesk.Infrastructure/Storage/Drafts/Sync/**` 或 `src/MailDesk.Infrastructure/Compose/Sync/**`（新建）：草稿同步的工作者與它的儲存寫入。
- **允許修改的既有程式**（只做本任務需要的部分，每一處在回報中列出）：`Sync/AccountSyncActor*.cs`（呼叫掛點：在每件工作之前的操作與資料夾命令之後、以及一輪的步驟之間；喚醒執行者的方法）、`Sync/IAccountSyncActor.cs` 與監督者（把喚醒要求轉給帳號的執行者）、`Protocols/Imap/ImapSession*.cs`（新增需要的命令：APPEND 與 APPENDUID、`UID SEARCH HEADER Message-ID`、抓取 ENVELOPE 與指定標頭、`UID SEARCH X-GM-MSGID`、以路徑 SELECT 草稿標籤的信箱）、P07-05a 的 `Storage/Drafts/**` 與 `MailRules.cs`／`MailStore.Recompute.cs`（**已提交的草稿也取代伺服器副本**：規格已改，P07-05a 只做了編輯中與已捨棄）。
- 測試：`tests/MailDesk.Infrastructure.Tests/Sync/Outbound/**`、`.../Storage/Drafts/Sync/**`（或 `Compose/Sync`）、`tests/MailDesk.Integration.Tests/Drafts/**`（Dovecot、故障注入代理、IMAP 重播）；需要當機測試時沿用 `tests/MailDesk.StorageCrashHost` 或 `OperationCrashHost` 的作法（新專案要在回報中提出）。

## 內容

1. **掛點**：執行者在 `RunOperationsAsync` 與 `RunFolderCommandsAsync` 之後依序執行登錄的寄出類工作（草稿同步是第一個，P07-13 的寄件副本第二個）；在一輪的步驟之間也執行（看 `ServicePendingWorkAsync`），用過命令連線開啟其他資料夾時回報給執行者（同操作）。執行者在帳號不是連線中、同步中、已同步時不執行它們。工作者可以要求喚醒執行者（草稿保存、捨棄、提交成功之後；下一個到期時間由執行者的等待考慮）。掛點與執行者的修改要讓既有的同步、操作與資料夾命令的測試全部照樣通過。
2. **前提**（規格 7.9 第 1 點）：帳號沒有草稿角色的集合或伺服器沒有 UIDPLUS 時，草稿的 `remote_state` 為 unsupported，不上傳。帳號之後具備條件時回到 local。
3. **上傳**（第 2、3 點）：時機、組裝（P07-10 的草稿副本：保留 Bcc、`X-MailDesk-Draft-Revision`）、先寫入 uploading 與修訂再 APPEND（旗標已讀與草稿）、以 APPENDUID 記下新副本（使用標籤的帳號以草稿標籤的信箱附加，並以 `UID FETCH` 取得 X-GM-MSGID）、刪除上一份副本（`UID STORE +FLAGS.SILENT (\Deleted)` 加 `UID EXPUNGE <uid>`；使用標籤的帳號在草稿標籤的信箱以 `UID SEARCH X-GM-MSGID` 找到 UID），只送 UID EXPUNGE、絕不送一般 EXPUNGE。上傳中當機或回覆遺失時依第 3 點最後一項核對。
4. **偵測其他用戶端的修改與刪除**（第 4 點）：以已確認的狀態判斷（草稿資料夾的每次同步之後、每次上傳之前）；別人的副本、採用、衝突（第 6 點）、記錄的副本不見了的兩種情形。判斷「草稿資料夾的世代沒有改變」與「記錄的副本已不存在」都只依同步寫入的已確認狀態，不另外查伺服器。
5. **捨棄的墓碑**（第 5 點）：10 秒後刪除記錄的副本與別人的副本（只刪草稿：寄出的郵件也有同一個 Message-ID），完成後刪除草稿與附件；P07-05a 的墓碑（`CompleteSent`、新信改帳號、捨棄伺服器上的草稿）都由你處理。
6. **採用**（第 7 點）的伺服器端：需要內文與附件時經既有的下載服務先下載，再交給 P07-05a 的本機採用。
7. **失敗**（第 9 點）：依 4.8 的錯誤類別；資料夾不存在時重新列出後重試一次；其他錯誤 1、5、15 分鐘後重試，之後每小時；草稿的伺服器狀態與原因經 P07-05a 的變動通知讓介面得知。
8. 日誌依第 10 點。

## 驗收條件

- **M15**（Integration，Dovecot）：本機修改與另一個 IMAP 用戶端（測試直接以 IMAP 對 Dovecot 附加一份同 Message-ID 的新版本並刪除舊的）同時修改同一份草稿時，同步之後兩個版本都在本機（原本的草稿與衝突副本，衝突副本的衝突來源正確），伺服器上最後有兩份各自的草稿；草稿開啟中時一律以衝突副本保留，原本的草稿的內容與修訂不變。
- 上傳與取代：上傳一份、修改後再上傳，伺服器的草稿資料夾只剩最新一份（`X-MailDesk-Draft-Revision` 等於最新修訂）；沒有送出一般 EXPUNGE（斷言命令紀錄）。
- 其他用戶端刪除：已同步、沒有開啟的草稿在伺服器被刪除後本機也刪除；開啟中或有未同步修改時重新上傳。
- 採用其他用戶端建立的草稿、捨棄後 10 秒刪除伺服器副本（含別人的副本，不刪寄件備份中同 Message-ID 的郵件）、提交成功後刪除伺服器副本。
- 上傳中在 APPEND 前後斷線（故障注入代理）與強制終止子程序：重新連線後以核對繫結，不產生重複的伺服器副本。
- 不支援的帳號（沒有 UIDPLUS、沒有草稿資料夾）不上傳，介面狀態正確。
- Gmail 以 IMAP 重播測試覆蓋：草稿標籤信箱的 APPEND、X-GM-MSGID 的取得與以它刪除舊副本（逐字命令）；真實 Gmail 的行為在 P07-17 由 Main 驗證。
- 已提交的草稿也取代伺服器副本（擴充 P07-05a 的測試與隨機測試）。
- 同步、操作、資料夾命令的既有 Infrastructure 與 Integration 測試全部通過；`Build,Format`、架構測試通過。

## 禁止事項

- 不送一般 EXPUNGE；不刪除不是草稿的郵件；不在寫入交易中等待網路；不改變同步的寫入路徑。
