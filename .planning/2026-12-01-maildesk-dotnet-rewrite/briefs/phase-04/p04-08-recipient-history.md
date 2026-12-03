# P04-08 討論串驗證與收件者歷史（Effort：high）

## 目標

1. 實作收件者歷史：每個帳號各自記錄與它往來過的位址，由交易參與者在郵件建立的同一個交易中更新，並提供排名查詢，供之後撰寫時的收件者自動完成（第 7 章）與本機聯絡人（第 10 章）使用。
2. 為已在 Phase 3 實作的歸入討論串補上規格 3.6 的表格化測試。

## 你獨佔的範圍

- `src/MailDesk.Infrastructure/Storage/Recipients/`（新資料夾，命名空間 `MailDesk.Infrastructure.Storage.Recipients`）
- `src/MailDesk.Infrastructure/Storage/MailboxStorageServiceCollectionExtensions.cs`：**只允許**加入你的交易參與者的註冊（必須排在郵件儲存之後），以及排名查詢的註冊。
- 測試：`tests/MailDesk.Infrastructure.Tests/Storage/Recipients/`；討論串的表格化測試放在 `tests/MailDesk.Infrastructure.Tests/Storage/Mail/` 的新檔案（既有的 `ThreadingTests.cs` 不修改）。

## 規格

`docs/SPEC.md` 4.15（收件者歷史，全部，主要依據）、4.18 的 `recipient` 資料表與 D16、3.6（歸入討論串）、3.8（「帳號本身的位址」的定義）、3.11（寫入與交易參與者）、4.13 第 5 點（同一個交易）。資料表在 `src/MailDesk.Infrastructure/Storage/Migrations/0002_sync.sql`（不修改）。Legacy 的對照：`.planning/2026-12-01-maildesk-dotnet-rewrite/research/legacy-02-sync-engine.md` 第 4.2、4.4 節與 10b 第 5、6 項。

儲存的 API：`IStorageWriter`／`IWriteTransaction`／`ITransactionParticipant`／`IStorageReader`（`src/MailDesk.Infrastructure/Storage/StorageContracts.cs`）；`MailStore` 與 `MailWriteLog`（`t.State<MailWriteLog>().Created` 是這個交易新建立的郵件）；Phase 3 的測試輔助 `MailFixture`、`TestMail`、`StorageScratch`。Wave 1 的 API 見 `briefs/phase-04/w2-wave1-api.md`（這個任務大概用不到）。

## 設計要求

1. **交易參與者**（4.15 第 2、3 點）：只處理這個交易中新建立的郵件（識別鍵第一次出現），所以搬移、世代重設、重新同步都不重複計算。不計：草稿、不可見的郵件（在這個交易結束時只有垃圾郵件或垃圾桶的副本）、From＋To＋Cc 合計超過 25 個位址的郵件。由帳號本身寄出的郵件（From 是帳號本身的位址）：To、Cc、Bcc 每個位址的寄出次數加一；其他郵件：From、To、Cc 中帳號本身以外的每個位址的收到次數加一。參與者必須在郵件儲存的參與者之後執行（它重算郵件的草稿旗標與成員關係），所以讀取的是重算後的狀態。
2. **排除**（4.15 第 4 點）：帳號本身的位址；本機部分以常見自動寄件者名稱開頭的位址（完整清單由你定義並以表格化測試固定，至少有 `noreply`、`no-reply`、`donotreply`、`do-not-reply`、`mailer-daemon`、`postmaster`、`bounce`、`notification`）；超過 40 個字元的位址；顯示名稱含「 via 」（郵件群組代寄）；本機部分在 `+` 之後有 8 個字元以上而且含數字（回覆權杖）。位址比對一律轉小寫。
3. **時間與顯示名稱**：`last_seen_at` 是往來郵件中最新的收信時間（只增不減）；顯示名稱是**收信時間最新**的那封郵件中的名稱。初次同步的回補是由新到舊寫入，所以較舊的郵件不得覆蓋較新的名稱；名稱為空時不覆蓋既有的名稱。
4. **排名查詢**（4.15 第 5 點）：`10 × 寄出次數 + min(收到次數, 9)` 由大到小，相同時依 `last_seen_at` 由新到舊；以帳號與前綴（位址或顯示名稱的開頭，不分大小寫）篩選，回傳前 N 筆。介面放在 Infrastructure 即可，第 7 章需要時再定義 Core 的介面。查詢要有索引支援或在回報中說明大量資料時的成本。
5. **不跨帳號**（D16）：主鍵包含帳號；帳號刪除時由外鍵串聯刪除。同一個位址在兩個帳號各有一列，彼此獨立。
6. 交易中不做網路請求、不讀寫檔案；SQL 一律參數化；遵守既有交易參與者的寫法（參考郵件儲存與全文索引的參與者）。

## 驗收條件

- **收件者歷史的表格化測試**：寄出與收到的計數、草稿與不可見的郵件不計、超過 25 個位址不計、每一條排除規則（自動寄件者清單逐項、長度、` via `、回覆權杖的邊界：`+` 之後 7 與 8 個字元、有無數字）、同一封郵件在另一個資料夾出現（第二份副本）不重複計算、世代重設後重新寫入不重複計算、回補順序下顯示名稱與 `last_seen_at` 正確、排名公式與同分的排序、前綴篩選。
- **D16**：兩個帳號往來同一個位址時各自計數；刪除其中一個帳號後另一個帳號的歷史不變。
- **歸入討論串的表格化測試**（規格 3.6 每一點）：X-GM-THRID 的歸入與參照的登記、取樣的組成（自己的 Message-ID、In-Reply-To 的最後一個、References 的第一個與最後 97 個、去重、正規化、空字串與超過 998 個字元不列入）、查詢順序、找不到時建立新的、不以主旨歸併、不合併既有的討論串、歸入後不改變。實作與規格不符時把實際行為固定在測試裡並回報，不修改 `Storage/Mail` 的程式。
- 參與者加入註冊後，Phase 3 的郵件儲存隨機操作測試（`MailStorePropertyTests`）與當機一致性測試（`StorageCrashTests`）仍然通過。
- `pwsh scripts/check.ps1 -Check Build,Format` 通過；你的測試與上述既有測試全部通過；**`dotnet test --project tests/MailDesk.Architecture.Tests` 通過**。

## 禁止

- 不修改 `Storage/Mail` 的程式（P04-07 會修改其中兩個檔案）、`0002_sync.sql`、`StorageContracts.cs`、`TestStorage.cs`。
- 不實作收件者自動完成的介面與本機聯絡人（第 7、10 章）。
