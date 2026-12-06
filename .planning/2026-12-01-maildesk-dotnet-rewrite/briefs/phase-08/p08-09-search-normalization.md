# P08-09 快取與搜尋的簡繁通用

- **Effort**：high　**依賴**：P08-07（轉換引擎）、P08-03（變體索引的結構）、P08-02（`ISearchTextNormalizer` 與查詢的比對）、P08-08（顯示的設定、保護詞與「功能是否開啟」的通知）——都已整合
- **先讀**：`briefs/phase-08/common.md`；規格 12.9（主要依據）、12.5（保護）、12.8（衍生內容的版本）、9.3 第 9 點、9.5、9.6 第 2 點；ADR-0017 第 14 點。現有程式：`src/MailDesk.Core/Search/SearchTextNormalizer.cs`（`ISearchTextNormalizer` 與預設的 `NoSearchTextNormalizer`）、`src/MailDesk.Infrastructure/Storage/Search/`（`SearchIndex` 的增量維護與補上、`search_document.variants_version`、變體索引的資料表、本機查詢對變體索引的比對）、`src/MailDesk.Core/Conversion/`（`IChineseConverter`、`ChineseTextProtection`）、P08-08 的顯示設定服務（全域模式、帳號覆寫、保護詞與版本、功能是否開啟與變更通知；名稱以整合後的程式為準）。

## 範圍

1. **正規化器**：以 OpenCC 實作 `ISearchTextNormalizer`：
   - 功能開啟（全域或任一帳號不是不轉換）而且引擎可以使用時：以 `s2twp`（不論顯示模式）並套用保護詞與文字層的保護轉換；與原文相同時傳回空。
   - 變體的版本：引擎版本、字典版本與保護詞版本的組合（字串）；功能關閉或引擎無法使用時為空。
   - 版本改變（功能開關、保護詞改變、引擎狀態改變）時引發通知。
   - 功能關閉時從不載入引擎。
2. **變體的寫入**：
   - 增量：郵件的主要索引列被（重新）寫入時，在同一個交易中寫入變體索引的主旨、內文與附件檔名的正規化文字（與原文相同的欄位寫空字串；整列都相同時不寫變體列），並寫入 `search_document.variants_version`；功能關閉時不寫、版本為空。以排在 `SearchIndex` 之後的交易參與者，或在 `SearchIndex` 中呼叫正規化器實作（選擇一個並說明）；不要在寫入交易中做會阻塞很久的事（轉換是記憶體中的運算，可以接受；引擎的第一次載入不能在寫入交易中發生——先在背景載入，未載入完成前的郵件交給補上）。
   - 補上：變體的版本與目前不同（含空）的郵件以背景優先級逐批（50 封）重寫變體，不重寫主要索引列；內文從內容檔案區重新萃取，內文已被回收的郵件只有主旨與附件檔名的變體。進度併入 `ISearchIndexStatus`（涵蓋範圍的「索引更新中」）。
   - 功能關閉時：以背景優先級清除變體並把版本設為空。
3. **查詢**：把正規化器接上本機查詢（P08-02 已經會使用它；確認「正規化值與原文相同時仍以原文比對變體索引」只在功能開啟時發生）、遠端搜尋（P08-04 的「原文 OR 正規化值」）與信內尋找（P08-06：`ReadingPaneHost.AttachFind` 的查詢值函式，在 `ReadingPaneView` 與 `StandaloneReaderWindow` 接上）。
4. **快取的失效**：確認 P08-08 的衍生內容快取鍵與清單的記憶體快取在字典或保護詞升級後不使用舊內容（以測試固定），並且一律由原文轉換。

## 不要做

- 顯示的管線、設定的介面（P08-08、P08-10）。

## 允許修改的共用檔案

- `src/MailDesk.Infrastructure/Storage/Search/` 中與變體有關的部分、`ISearchIndexStatus` 的實作中補上進度的部分。
- 信內尋找的查詢值接線（`ReadingPaneView`、`StandaloneReaderWindow` 呼叫 `AttachFind` 的地方）。
- 相依注入：在你的範圍內提供 `Add…()`，由 Main 接到桌面程式（取代預設的 `NoSearchTextNormalizer`）。

## 驗收

- O06：簡體原文的郵件以台灣詞彙找到、繁體原文的郵件以簡體輸入找到、一到二字的中文與簡繁混合都找得到應命中的郵件；保護詞不被正規化；欄位詞項比對兩種索引的同一欄位。
- O05：字典版本或保護詞改變後，變體的版本不同的郵件被補上、主要索引列不被重寫、衍生內容快取不使用舊內容、不重複轉換（輸入永遠是原文）。
- 功能開關：開啟後補上變體、關閉後清除變體且查詢只比對主要索引、關閉時不載入引擎（以測試觀察）。
- 增量寫入與補上同時進行時結果一致；交易失敗時變體與 `search_document` 都沒有寫入。
- 信內尋找以簡體輸入時在轉換後的內文中找得到（WebView 測試或 ViewModel 測試加上查詢值的單元測試）。
- `pwsh scripts/check.ps1 -Check Build,Format`、架構測試、Core、Infrastructure（`Search`、`Conversion`、`Storage`）、受影響的 Presentation 測試通過。
