# P04-09 內文與附件下載服務（Effort：high）

## 目標

實作郵件內容的下載：背景預抓內文與小的內嵌部分、使用者開啟討論串時的優先下載、附件與完整原始內容的按需下載（進度、取消、分段寫入暫存檔），以及失敗的退避；下載的內容依傳輸編碼解碼後寫入內容檔案區，並由同一個交易更新下載完整性、摘要與全文索引。同時把讀取與全文索引中重複的字元集解碼統一為 P04-07 的解碼器。

## 你獨佔的範圍

- `src/MailDesk.Infrastructure/Downloads/`（新資料夾，命名空間 `MailDesk.Infrastructure.Downloads`）
- `src/MailDesk.Core/Content/`（新資料夾）：介面與之後的閱讀畫面要用的請求與結果型別（請求內文、下載附件、匯出原始郵件）。
- 解碼的統一：`src/MailDesk.Infrastructure/Storage/Search/SearchDocument.cs` 與 `src/MailDesk.Infrastructure/Storage/Reading/StorageThreadReader.cs` 中的字元集解碼與 HTML 轉文字，改用 `Mime/BodyTextDecoder` 與 `Mime/HtmlText`；以及它們既有的測試。
  - `BodyTextDecoder` 是需要日誌的執行個體。`new SearchIndex(content)`、`new StorageThreadReader(...)`、`SearchDocument.Create(...)` 在 E2E、當機測試主程式、`tools/MailDesk.SyntheticMail`、`SyncHarness` 等處都有呼叫：**既有的呼叫端不必修改就能編譯**（解碼器以選擇性參數或內部預設傳入）。
  - `src/MailDesk.Infrastructure/Storage/MailboxStorageServiceCollectionExtensions.cs`：只允許修改註冊 `BodyTextDecoder`（TryAdd）與把它傳給這兩個類別的那幾行。
- 測試：`tests/MailDesk.Infrastructure.Tests/Downloads/`、`tests/MailDesk.Integration.Tests/Downloads/`。

## 規格

`docs/SPEC.md` 4.14（全部，主要依據）、3.10（MIME 部分、傳輸編碼、下載完整性、摘要）、3.14（內容檔案區）、3.15（全文索引在寫入內文的同一個交易中更新）、4.7 第 2 點（下載連線）、4.8（錯誤分類）、4.1 第 3 點（只用 `BODY.PEEK`）。`docs/TESTING.md` 的 M17。Legacy 的對照：`.planning/2026-12-01-maildesk-dotnet-rewrite/research/legacy-02-sync-engine.md` 第 3.7、3.8 節與 10b 第 10、11 項。

API：`briefs/phase-04/w2-wave1-api.md`（配接器的 `DownloadAsync`、MIME 建模的 `TransferDecoding`、`BodyTextDecoder`、`MessageSnippet`）、`briefs/phase-04/w3-wave2-api.md`（下載連線的入口 `RunDownloadAsync`、同步的狀態、測試輔助）；郵件儲存的 `WritePartContent`、`WriteRawContent`、`SetSnippet`；內容檔案區 `ContentStore`。

## 設計要求

1. **預抓**（4.14 第 2 點）：背景，在下載連線上依收信時間由新到舊處理：下載完整性為只有標頭、收信時間在 90 天內（草稿不限）、有副本不在垃圾郵件與垃圾桶的郵件，每個步驟 30 封；只下載單一部分 2 MB 以下的內文部分與 512 KB 以下的內嵌部分。
2. **按需**（4.14 第 3 點）：開啟討論串時，介面請求其中郵件的內文與內嵌部分，以互動優先級處理，優先於預抓；被顯示的郵件最先。附件與完整原始內容只在使用者開啟、儲存或匯出時下載。
3. **副本的選擇**（4.14 第 4 點）：收件匣的副本優先，其次其他不在垃圾郵件與垃圾桶的副本，最後垃圾郵件與垃圾桶；伺服器回報副本不存在時換下一份；都失敗時這次不下載。
4. **下載與寫入**（4.14 第 5、6 點）：大的部分與完整原始內容以 1 MB 的區段下載，不整個放在記憶體；以 `TransferDecoding.Open` 依 `message_part.transfer_encoding` 解碼（完整原始內容不解碼）；回報進度、可以取消，取消時不留下暫存檔。`ContentStore.WriteAsync(Stream)` 已經負責寫入唯一的暫存檔、計算雜湊、清空後依 3.14 改名，以及失敗或取消時刪除暫存檔：把 `ImapSession.DownloadAsync` 的輸出經 `TransferDecoding.Open` 接到它（例如以 `System.IO.Pipelines` 串接，或先寫入內容檔案區之外的暫存檔再解碼，取消時刪除），**不修改 `ContentStore`**。完成後以 `WritePartContent`／`WriteRawContent` 寫入參照（下載完整性由儲存重算）。內文下載後以 `BodyTextDecoder` 與 `MessageSnippet.FromBody` 更新摘要（3.10 第 5 點）；全文索引由既有的交易參與者處理。
5. **失敗與重試**（4.14 第 7 點）：預抓失敗的郵件在記憶體中依 1 分鐘、10 分鐘、1 小時退避，之後這次執行不再預抓它；按需請求不受退避限制。不留下任何永久的失敗佔位。
6. **匯出原始郵件**（4.14 第 8 點）：需要完整原始內容；離線時回報需要連線，並列出尚未下載的部分與大小（M17）。
7. **解碼的統一**：`SearchDocument` 與 `StorageThreadReader` 各自的字元集解碼沒有別名表（`x-gbk` 會被當成 UTF-8），改用 `BodyTextDecoder` 與 `HtmlText`；行為差異（例如 `<title>` 的內容不再出現在搜尋文字中）在回報中列出，既有測試的預期值依新行為更新並說明理由。提供 `BodyTextDecoder` 的註冊。
8. **連線**：所有下載都經由 `MailSyncSupervisor.RunDownloadAsync`（優先級 `DownloadPriority.Interactive`／`Prefetch`），不自行建立 IMAP 連線（同步執行者是唯一使用帳號連線的元件）。工作內先 `ExamineAsync`，**回傳的 `UidValidity` 與副本的世代不同時視為這份副本不存在**；`FolderMissing`、`MessageMissing` 也換下一份副本。無法建立連線（`MailErrorException` 的網路類）是「需要連線」；帳號的執行者沒有在執行（`InvalidOperationException`）時不下載。單元測試需要替身時，在 `Downloads/` 定義窄的介面或委派，由轉接類別以監督者實作。
9. **預抓的驅動**：由一個背景服務驅動，帳號的同步狀態成為 `Synced` 或有新郵件寫入之後檢查待預抓的郵件（可訂閱 `IMailSyncService` 的狀態）；帳號沒有在執行的同步執行者時不預抓。時間以注入的 `TimeProvider` 取得。
10. 提供 `IServiceCollection` 的擴充方法註冊下載服務；桌面程式的接線由 Main 在整合時處理，你不修改 `src/MailDesk.Desktop`。

## 驗收條件

- 整合測試以 `SyncHarness` 執行同步執行者（加入 `ProcessWideMimeSettings` 集合；不要修改 `tests/MailDesk.Integration.Tests/Sync/` 中的輔助類別，需要時在自己的資料夾包裝）。
- **M17**（Dovecot 整合測試）：一封含 50 MB 附件的郵件，只下載內文後下載完整性為已有內文、可以讀到內文，附件沒有被下載；離線（連線中斷）時要求匯出原始郵件，回報需要連線並列出附件部分與它的大小；恢復連線後下載完整原始內容，完整性變為完整原始內容，匯出的位元組與伺服器上的原始郵件相同。
- 預抓的政策（90 天、草稿、垃圾郵件與垃圾桶、2 MB 與 512 KB 的上限、每步 30 封）、按需優先於預抓、副本的選擇與換副本、取消時刪除暫存檔、進度回報、失敗的退避與按需不受退避的測試。
- base64 與 quoted-printable 的部分下載後的內容檔案等於解碼後的位元組；Big5 與 GB18030 的內文摘要正確。
- 整個下載過程逐字稿只有 `BODY.PEEK`，沒有寫入類命令。
- 解碼統一之後，Phase 3 的讀取、全文索引與 PerfLab 相關的測試仍然通過（行為差異依第 7 點說明）。
- `pwsh scripts/check.ps1 -Check Build,Format` 通過；你的單元與整合測試全部通過；**`dotnet test --project tests/MailDesk.Architecture.Tests` 通過**。

## 禁止

- 不修改同步執行者、配接器、MIME 建模、郵件儲存的程式；需要變更時在回報中提出。
- 不實作閱讀畫面與附件的介面（Phase 5）；不實作附件存檔時的檔名清理與開啟前的警示（Phase 5）。
