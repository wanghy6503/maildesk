# P08-04 遠端搜尋

- **Effort**：high　**依賴**：P08-02（查詢語言與本機查詢，已整合）
- **先讀**：`briefs/phase-08/common.md`；規格 9.2 第 7 點（各詞項在遠端的對照）、9.6（主要依據）、9.7 第 4 點、4.8（錯誤分類）、4.12 第 9 點與 4.13（摘要與寫入路徑）、4.14 第 3 點（按需下載）；ADR-0017 第 1、2、7 點；`docs/notes/mailkit5-usage.md`（IMAP `SEARCH`、`UID SEARCH` 與失敗語意）。現有程式：`src/MailDesk.Core/Search/`（語法樹、`ISearchTextNormalizer`、`SearchCoverage`）、`src/MailDesk.Infrastructure/Storage/Search/`（本機查詢與 `ISearchThreadListQuery`）、同步執行者（`src/MailDesk.Infrastructure/Sync/AccountSyncActor*`、寄出類工作的掛點 `IOutboundWorkSource` 可以參考它怎麼插入工作）、IMAP 工作階段（`src/MailDesk.Infrastructure/Protocols/Imap/`）、內文下載（`src/MailDesk.Infrastructure/Downloads/`）。

## 範圍

1. **轉換（Core 或 Infrastructure 的純邏輯）**：語法樹 → 遠端查詢。遠端查詢是本機查詢的超集合：不支援的子樹以「全部」取代（在 AND、OR、否定之下都一樣），取代之後等於「全部」時不送出；只有位置、狀態、時間的查詢不送出。
   - IMAP：MailKit 的 `SearchQuery`（`TEXT`、`FROM`、`TO`／`CC`／`BCC`、`SUBJECT`、`BODY`、`SEEN`／`UNSEEN`、`FLAGGED`／`UNFLAGGED`、`DRAFT`、`SINCE`／`BEFORE`、`LARGER`／`SMALLER`、`NOT`、`OR`），非 ASCII 的值使用 UTF-8 字元集。
   - Gmail：`X-GM-RAW` 的字串（`from:`、`to:`、`subject:`、`filename:`、`in:`、`label:"名稱"`、`is:`、`has:attachment`、`after:`／`before:` 以 Unix 秒數、`larger:`／`smaller:`、`-`、`OR`、括號），值必要時加引號並跳脫。
   - 簡繁通用：`ISearchTextNormalizer` 傳回的正規化值與原文不同時，以「原文 OR 正規化值」送出。
   - 頂層 AND 中的 `in:` 決定 IMAP 搜尋哪些資料夾；範圍（9.4）決定預設的資料夾；不含垃圾桶與垃圾郵件，除非查詢或「也搜尋垃圾桶與垃圾郵件」要求。
2. **執行（同步執行者）**：本機第一頁完成後，搜尋的檢視對範圍內每個同步中或已同步的帳號要求一次遠端搜尋；帳號的同步執行者以互動優先級在命令連線上執行（不打斷同步太久：每個資料夾一個命令），依 UID 由大到小取前 200 個命中：
   - 本機已有副本而只有標頭：要求內文的按需下載（不受預抓的 90 天與退避限制）。
   - 本機沒有的 UID：以完整摘要抓取，經同步的寫入路徑寫入，不改變檢查點；再下載內文。
   - 「再找 200 封」：同一查詢、下一段。
   - 取消：搜尋的檢視離開、範圍或查詢改變時取消尚未完成的搜尋與它要求的抓取與下載；已寫入的郵件保留。
   - 伺服器回報不支援 UTF-8 字元集時，這個帳號不做遠端搜尋並回報原因。
3. **狀態**：每個帳號的遠端搜尋狀態（搜尋中、完成與帶回的封數、還有更多、沒有執行與原因：需要連線、沒有在同步、伺服器不支援、查詢只有本機條件）加入 `SearchCoverage`（9.7 第 4 點），隨搜尋清單的狀態通知送出；世代不是目前世代的狀態丟棄。
4. 錯誤依 4.8 分類；帳號層級的問題只回報在狀態中，不另跳通知；遠端失敗不影響本機結果。

## 不要做

- 搜尋介面的顯示與「再找 200 封」的按鈕（P08-05，你提供方法與狀態）；OpenCC 的正規化實作（P08-09）。

## 允許修改的共用檔案

- 同步執行者與 IMAP 工作階段中新增遠端搜尋的部分（不改變既有同步步驟的行為）；`SearchCoverage` 與搜尋清單狀態中新增遠端的部分。
- 相依注入：在你的範圍內提供 `Add…()`，由 Main 接到桌面程式。

## 驗收

- 轉換：表格化測試涵蓋每個詞項在 IMAP 與 Gmail 的結果、超集合的性質測試（隨機語法樹：遠端查詢比對到的郵件集合包含本機查詢的；以不支援的子樹取代為「全部」的規則）、只有本機條件時不送出、原文 OR 正規化值。
- 對測試伺服器（Dovecot）的整合測試：本機只有標頭的郵件經遠端搜尋後內文被下載、成為本機結果；回補範圍外的 UID 被抓取並寫入、之後回補不重複；中文值（UTF-8）；上限 200 與再找下一段；取消後沒有後續的抓取；在 OR 與否定之下的不支援條件不讓遠端漏找。
- Gmail 以重播測試覆蓋 `X-GM-RAW` 的命令與回應。
- 狀態：每個帳號的遠端狀態與原因正確、世代過期的狀態被丟棄。
- `pwsh scripts/check.ps1 -Check Build,Format`、架構測試、Core、Infrastructure（`Search`、`Sync`、`Protocols`）、Integration 中你新增的與受影響的測試通過。
