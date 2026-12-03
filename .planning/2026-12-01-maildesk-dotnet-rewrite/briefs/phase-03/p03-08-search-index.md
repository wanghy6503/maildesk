# P03-08 全文索引骨架（Effort：high）

## 目標

實作以郵件為單位的全文索引的維護：兩個 FTS5 表（schema 已在 `0001_initial.sql`）的文字萃取與正規化、在寫入交易中隨郵件變動整列重寫、郵件清除時刪除、背景重建。查詢的路由與搜尋介面屬於 Phase 9，這裡只提供一個供測試與之後使用的最小查詢函式（依 ADR-0005 第 19 點路由並回傳郵件識別碼）。

## 你獨佔的範圍

- `src/MailDesk.Infrastructure/Storage/Search/`（命名空間 `MailDesk.Infrastructure.Storage.Search`）
- `tests/MailDesk.Infrastructure.Tests/Storage/Search/`

## 規格

`docs/SPEC.md` 3.2 第 2 點、3.15（全部）、3.17 的 D12、3.20 的對應列；ADR-0005 決策第 19 點；`docs/notes/sqlite-fts-verification.md`（正規化與路由的依據與已知限制）。量測工具 `tools/MailDesk.PerfLab/Storage/SearchSchema.cs` 的 `Segment`、`LatinText`、`ContainsCjk`、`Phrase` 是驗證過的做法：把它們移到產品程式（PerfLab 改為參考產品的實作，量測結果不得改變），不要重新發明。

## 設計要求

1. **文字萃取**：主旨；寄件者是 From 的名稱與位址；收件者是 To、Cc、Bcc 的名稱與位址；內文是內文角色的 MIME 部分的文字——純文字直接使用，HTML 去掉標記、指令碼與樣式並解碼字元參照——依部分的字元集解碼，最多 15,000 個字元；尚未下載時是空字串。變體欄位目前是空字串。萃取是純函式，增量維護與重建共用。
2. **增量維護**：一個交易參與者，在郵件儲存的參與者之後執行，對交易中新增或索引欄位改變的郵件整列重寫兩個索引（以 rowid 刪除再插入），對被清除的郵件刪除。哪些郵件被動到、哪些被清除，以郵件儲存提供的交易狀態取得（W1 整合後補上實際型別）。內文從內容檔案區讀取。
3. **重建**：清空兩個索引後以背景請求逐批（約 200 封一個交易）重寫；提供進度回報與取消；中途取消後索引是部分的，再次重建從頭開始。
4. **最小查詢**：輸入一段文字，依 ADR-0005 第 19 點的路由（含中日韓字元或正規化後不超過兩個字元走 unigram 片語，否則走非中日韓 trigram；以空白分隔的多個詞各自路由後取交集），依 rowid 由大到小回傳最多 N 個郵件識別碼。

## 驗收條件

- 新增、更新（主旨、位址、內文下載、內文被回收）、刪除（清除）的索引測試：以查詢函式驗證找得到與找不到。
- 重建結果與增量結果一致：同一份資料以增量維護建立的索引與重建後的索引，對一組查詢（中文一字、二字、多字、英文短詞、英文子字串、位址、數字）回傳完全相同的識別碼。
- rowid 等於郵件識別碼（D12）。
- PerfLab 改為參考產品實作後，`fts-correctness` 情境的結果不變（以 `dotnet run --project tools/MailDesk.PerfLab -c Release -- <只跑該情境的參數>` 或等效方式驗證，回報中附上輸出）。
- `pwsh scripts/check.ps1 -Check Build,Format` 通過，你的測試全部通過。

## 禁止

- 不修改契約檔、schema、郵件儲存與內容檔案區的程式；需要它們提供額外資訊時在回報中提出。
- 不實作搜尋介面、搜尋語法、搜尋結果的排序與摘要（Phase 9）。

## 可用的 API 與整合方式

讀 `briefs/phase-03/w2-storage-core-api.md`（與本檔同一資料夾）。

- 被動到的郵件：`t.State<MailWriteLog>()` 的 `Created`（寫入全部欄位）、`BodyWritten`（重寫內文）、`Deleted`（刪除）。郵件寫入後標頭欄位不會再改變；快取回收不改變已索引的文字（規格 3.15 第 4 點與 3.14 第 6 點）。
- 你的交易參與者要在 `MailStore` 之後登錄（寫入者依登錄順序呼叫）。
- 內文：讀該郵件 `message_part` 中角色為 `body` 且有 `content_hash` 的列（含 `content_type`、`charset`），以 `ContentStore.TryOpenRead` 讀取。字元集名稱無法辨識時以 UTF-8 解碼；Big5、GB18030 需要 `CodePagesEncodingProvider`，產品會在啟動時登錄，測試中自行登錄。內容檔案不存在時當作尚未下載（空字串），不擲出例外。
- 測試資料以 `MailFixture` 或 `StorageScratch` 加真正的寫入者建立；內容檔案以 `ContentStore` 寫入暫存目錄後再以 `WritePartContent` 參照。
