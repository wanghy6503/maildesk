# P08-03 索引管線

- **Effort**：high　**依賴**：Phase 3 的全文索引骨架（已完成）
- **先讀**：`briefs/phase-08/common.md`；規格 3.15、9.5、9.11、12.9 第 1、4 點（變體索引的結構，寫入由 P08-09 負責）；`docs/notes/sqlite-fts-verification.md`；現有程式 `src/MailDesk.Infrastructure/Storage/Search/`（`SearchIndex`、`SearchText`、`SearchDocument`、`SearchQuery`）與它的測試 `tests/MailDesk.Infrastructure.Tests/Storage/Search/`。

## 範圍

1. **移轉 `0009_search_index.sql`（你擁有）**：
   - 重建 `search_unigram` 與 `search_trigram`：欄位依序為 `subject, sender, recipients, body, attachments`（移除 `variants`），其餘設定與現在相同（無內容、可刪除、分詞器不變）。
   - 新增 `search_variant_unigram` 與 `search_variant_trigram`：欄位 `subject, body, attachments`，設定分別與主要的兩個索引相同。本任務只建立、不寫入（P08-09 寫入）。
   - 新增 `search_document`：每封郵件一列，`message_id`（主鍵，參照 `message`，郵件刪除時串聯刪除）、`index_version`、`body_indexed`（0／1）、`variants_version`（可為空；本任務一律寫空值）。
   - 移轉之後索引是空的、`search_document` 也是空的；第 3 點的補上工作會在背景重新索引所有郵件。
2. **增量維護**（`SearchIndex` 作為交易參與者的路徑）：
   - 寫入附件檔名欄位：角色為 `attachment`、有檔名的部分的檔名，以空白分隔，經與其他欄位相同的正規化。
   - 每次寫入或刪除索引列時，在同一個交易中寫入或刪除 `search_document`（版本是目前的索引版本；`body_indexed` 是這次寫入時有沒有任何內文部分的內容）。
   - 郵件的 MIME 部分（附件檔名）寫入的時機要確認：部分通常與郵件同一個交易寫入，但若有之後才補上 BODYSTRUCTURE 的路徑，附件檔名改變時也要整列重寫。
3. **補上工作**（索引版本與移轉之後）：
   - 以背景優先級、每批 50 封、每批一個交易，處理「沒有 `search_document` 列或版本不是目前版本」的郵件，收信時間新的先、舊的後。應用程式啟動後自動開始（作為儲存相關的主機服務或由既有的啟動流程觸發，選擇一個並說明）；與增量維護重疊時，兩者都是整列重寫，結果相同。
   - 提供進度給涵蓋範圍使用：`ISearchIndexStatus`（放在 Core 的 `MailDesk.Core.Search`，介面層要用）——目前尚未索引的郵件數、總數、是否正在補上，以及改變時的通知（可以在任何執行緒上通知；通知頻率要節制，例如每批一次）。
   - 可以取消（應用程式結束時）；下次啟動從剩下的繼續（依 `search_document` 判斷，不需要另外的檢查點）。
4. **完整重建**：現有的 `RebuildAsync` 改為同時清空並重寫 `search_document`；在 `tools/MailDesk.SyncCli` 加一個 `rebuild-search` 命令（與其他命令相同的設定檔與執行個體鎖規則，顯示進度）。
5. **不變**：`SearchQuery.FindMessages`（最小的查詢）要在新的欄位下繼續可用（P08-02 會取代它）；`tools/MailDesk.PerfLab`、`tools/MailDesk.SyntheticMail` 與端對端測試的合成信箱都使用 `SearchIndex`，要繼續可以建置與執行。

## 不要做

- 不實作查詢語言、查詢規劃與涵蓋範圍的計數（P08-02）；不寫入變體索引（P08-09）。
- 不修改 `SearchText` 的正規化規則（NFKC 加中日韓切分、英數萃取）；P08-02 與 P08-09 依賴它。若你認為規則有錯，回報。

## 允許修改的共用檔案

- `src/MailDesk.Infrastructure/Storage/Migrations/` 新增你的指令稿（若移轉清單需要登錄，做最小的修改）。
- `tools/MailDesk.SyncCli` 中與新命令有關的檔案。

## 驗收

- 移轉的測試：從 `0008` 的資料庫移轉後，結構正確（欄位、分詞器、`search_document` 的外鍵與串聯刪除），既有的郵件都在補上的範圍內。
- 增量維護：附件檔名可以由現有的最小查詢找到（中文檔名、長檔名、多個附件）；索引列與 `search_document` 在同一交易中寫入與刪除（交易失敗時兩者都沒有寫入）；內文下載後 `body_indexed` 變成 1，快取回收後索引與 `body_indexed` 不變。
- 補上工作：版本不同或沒有索引狀態的郵件被補上（新的先）；可以取消並從剩下的繼續；進度通知的數字正確；與增量維護同時進行時結果與只做增量相同。
- 規格要求的查詢測試資料（長主旨、兩字姓名、英文技術詞、混合標點）以現有的最小查詢驗證索引內容可以被找到（完整的查詢語言在 P08-02）。
- `rebuild-search` 命令的測試（或以 SyncCli 既有的測試方式）。
- `pwsh scripts/check.ps1 -Check Build,Format`、架構測試、Infrastructure 的 `Storage` 命名空間、Integration 中使用到搜尋索引的測試通過。
